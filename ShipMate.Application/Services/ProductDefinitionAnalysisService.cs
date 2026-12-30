using System.Text.Json;
using System.Text.Json.Nodes;
using AutoMapper;
using Microsoft.Extensions.Logging;
using ShipMate.Application.Ai;
using ShipMate.Application.Ai.Define;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Application.Services;

public class ProductDefinitionAnalysisService : IProductDefinitionAnalysisService
{
    private static readonly Lazy<string> SystemInstruction =
        new(() => AiResources.ReadText(DefinePrompts.SystemInstructionFile));

    private static readonly Lazy<string> OutputSchema = new(() => AiSchemaBuilder.Build(
        AiResources.ReadText(DefinePrompts.SchemaFile),
        typeof(FeatureRole), typeof(FeatureOrigin), typeof(AiVerdict), typeof(DefineEdgeCaseKind)));

    private static readonly Lazy<string> QuestionsInstruction =
        new(() => AiResources.ReadText(DefinePrompts.QuestionsInstructionFile));

    private static readonly Lazy<string> QuestionsSchema =
        new(() => AiResources.ReadText(DefinePrompts.QuestionsSchemaFile));

    private readonly IProductDefinitionRepository _productDefinitionRepository;
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IAiGateway _aiGateway;
    private readonly IMapper _mapper;
    private readonly ILogger<ProductDefinitionAnalysisService> _logger;

    public ProductDefinitionAnalysisService(
        IProductDefinitionRepository productDefinitionRepository,
        IWorkspaceAccessGuard workspaceAccessGuard,
        IAiGateway aiGateway,
        IMapper mapper,
        ILogger<ProductDefinitionAnalysisService> logger)
    {
        _productDefinitionRepository = productDefinitionRepository;
        _workspaceAccessGuard = workspaceAccessGuard;
        _aiGateway = aiGateway;
        _mapper = mapper;
        _logger = logger;
    }

    public async Task<AnalyzeProductDefinitionResponse> AnalyzeAsync(
        Guid userId, Guid workspaceId, AnalyzeProductDefinitionRequest? request, CancellationToken cancellationToken = default)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);
        if (productDefinition is null)
        {
            productDefinition = new ProductDefinition
            {
                WorkspaceId = workspaceId,
                Status = ProductDefinitionStatus.Draft
            };
            await _productDefinitionRepository.AddAsync(productDefinition);
        }

        if (productDefinition.IsLocked)
        {
            throw new ProductDefinitionLockedException();
        }

        var isReanalysis = await _productDefinitionRepository.HasSuccessfulAnalysisRunAsync(productDefinition.Id);
        var features = productDefinition.Features.OrderBy(f => f.Position).ToList();

        var answeredNow = ToAnsweredQuestionsInput(request?.AnsweredQuestions);
        var skippedNow = (request?.SkippedQuestions ?? []).Select(q => q.Trim()).ToList();
        var stored = productDefinition.AnsweredQuestions;

        var input = new DefineAnalysisInput
        {
            VisionPrompt = workspace.VisionPrompt,
            CommittedFeatures = ToCommittedInput(features),
            Constraints = productDefinition.Constraints,
            ExistingFeatures = isReanalysis ? features.Select(ToExistingFeatureInput).ToList() : [],
            CurrentPersona = isReanalysis ? ToPersonaInput(productDefinition.LockedPersona) : null,
            Instruction = request?.Instruction,
            ReassessPersona = request?.ReassessPersona ?? false,
            AnsweredQuestions = answeredNow,
            EarlierAnswers = ToEarlierAnswersInput(stored, answeredNow),
            SkippedQuestions = ToSkippedInput(stored, answeredNow, skippedNow)
        };

        var run = new AiAnalysisRun
        {
            ProductDefinitionId = productDefinition.Id,
            RunByUserId = userId,
            VisionPromptSnapshot = workspace.VisionPrompt,
            ConstraintsSnapshot = productDefinition.Constraints is null
                ? null
                : JsonSerializer.Serialize(productDefinition.Constraints, AiJson.Options),
            Model = _aiGateway.Model
        };
        await _productDefinitionRepository.AddAnalysisRunAsync(run);

        var keptFeatureIds = features
            .Where(f => !FeatureRegenerationPolicy.CanRegenerate(f))
            .Select(f => f.Id.ToString())
            .ToList();

        var output = await RequestAnalysisAsync(input, keptFeatureIds, run, cancellationToken);

        // Worked out before the output is applied, while the features still hold their old name and criteria.
        var answers = (input.AnsweredQuestions ?? [])
            .Select(a => (Answer: a, Claimed: ClaimedFeatureIds(output, a.Id), Concerned: ConcernedFeatureIds(output, features, a)))
            .ToList();
        var unappliedAnswers = answers
            .Select(a => ReportIfUnapplied(a.Answer, a.Claimed, a.Concerned, features, output))
            .OfType<UnappliedAnswerDto>()
            .ToList();
        var answeredAbout = answers.SelectMany(a => a.Concerned).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removedDependencies = await ApplyOutputAsync(productDefinition, features, output, answeredAbout);

        // Only after a successful run: an answer kept from a failed one would never reach the criteria as a new one.
        if (answeredNow is not null || skippedNow.Count > 0)
        {
            productDefinition.AnsweredQuestions = MergeAnswers(stored, answeredNow ?? [], skippedNow, DateTime.UtcNow);
        }

        run.Succeeded = true;
        productDefinition.MarkModified(DateTime.UtcNow);
        await _productDefinitionRepository.SaveChangesAsync();

        return new AnalyzeProductDefinitionResponse
        {
            ProductDefinition = _mapper.Map<ProductDefinitionDto>(productDefinition),
            RemovedDependencies = removedDependencies,
            ClarifyingQuestions = output.ClarifyingQuestions.Select(ClarifyingQuestionDto.From).ToList(),
            UnappliedAnswers = unappliedAnswers
        };
    }

    public async Task<DefineQuestionsResponse> AskQuestionsAsync(
        Guid userId, Guid workspaceId, AnalyzeProductDefinitionRequest? request, CancellationToken cancellationToken = default)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);
        var productDefinition = await _productDefinitionRepository.GetByWorkspaceIdAsync(workspaceId);
        if (productDefinition is { IsLocked: true })
        {
            throw new ProductDefinitionLockedException();
        }

        var input = new DefineAnalysisInput
        {
            VisionPrompt = workspace.VisionPrompt,
            CommittedFeatures = ToCommittedInput(productDefinition?.Features.OrderBy(f => f.Position) ?? Enumerable.Empty<Feature>()),
            Constraints = productDefinition?.Constraints,
            Instruction = request?.Instruction
        };

        var response = await _aiGateway.GenerateJsonAsync(new AiJsonRequest
        {
            Purpose = AiCallPurpose.DefineAnalysis,
            SystemInstruction = QuestionsInstruction.Value,
            UserPrompt = JsonSerializer.Serialize(input, AiJson.PromptOptions),
            JsonSchema = QuestionsSchema.Value
        }, cancellationToken);

        DefineAnalysisOutput? output;
        try
        {
            // Only the questions are read; the sketch the AI writes before them is its own working.
            output = JsonSerializer.Deserialize<DefineAnalysisOutput>(response.Json, AiJson.Options);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "DEFINE questions for workspace {WorkspaceId} came back malformed.", workspaceId);
            throw new AiOutputInvalidException(response.Json);
        }

        if (output?.ClarifyingQuestions is null || output.ClarifyingQuestions.Any(q =>
            q?.Id is null || q.Question is null || q.FeatureName is null || q.SuggestedAnswers is null))
        {
            throw new AiOutputInvalidException(response.Json);
        }

        DefineClarifyingQuestionRules.DropTechnical(output, workspace.VisionPrompt);
        DefineClarifyingQuestionRules.Clean(output, []);
        return new DefineQuestionsResponse
        {
            ClarifyingQuestions = output.ClarifyingQuestions.Select(ClarifyingQuestionDto.From).ToList()
        };
    }

    private static List<DefineCommittedFeatureInput> ToCommittedInput(IEnumerable<Feature> features) => features
        .Where(f => f.Origin == FeatureOrigin.FromCommittedList)
        .Select(f => new DefineCommittedFeatureInput
        {
            Id = f.Id.ToString(),
            Name = f.Name,
            Description = f.Description
        })
        .ToList();

    // Calls the AI and returns a validated result. Every failure is recorded on the run before rethrowing,
    // so a failed attempt is still traceable, but no feature is ever saved from a bad result.
    private async Task<DefineAnalysisOutput> RequestAnalysisAsync(
        DefineAnalysisInput input, IReadOnlyCollection<string> keptFeatureIds, AiAnalysisRun run,
        CancellationToken cancellationToken)
    {
        AiJsonResponse response;
        try
        {
            response = await _aiGateway.GenerateJsonAsync(new AiJsonRequest
            {
                Purpose = AiCallPurpose.DefineAnalysis,
                SystemInstruction = SystemInstruction.Value,
                UserPrompt = JsonSerializer.Serialize(input, AiJson.Options),
                JsonSchema = OutputSchema.Value
            }, cancellationToken);
        }
        catch (AppException ex) when (ex is AiRateLimitedException or AiProviderUnavailableException or AiOutputInvalidException)
        {
            await RecordFailedRunAsync(run, ex.ErrorCode, (ex as AiOutputInvalidException)?.RawResponse);
            throw;
        }

        run.Model = response.Model;
        run.RawResponse = response.Json;

        DefineAnalysisOutput? output = null;
        IReadOnlyList<string> errors;
        try
        {
            output = JsonSerializer.Deserialize<DefineAnalysisOutput>(response.Json, AiJson.Options);
            if (output is not null)
            {
                KeepStoredOrigins(output, input.ExistingFeatures);
            }

            errors = output is null
                ? ["The AI returned an empty result."]
                : DefineAnalysisOutputValidator.Validate(
                    output, input.CommittedFeatures.Select(f => f.Id).ToList(), keptFeatureIds);
        }
        catch (JsonException ex)
        {
            errors = [$"The AI returned malformed JSON: {ex.Message}"];
        }

        if (errors.Count > 0)
        {
            _logger.LogWarning("DEFINE analysis rejected for run {RunId}: {Errors}", run.Id, string.Join(" | ", errors));
            await RecordFailedRunAsync(run, string.Join(Environment.NewLine, errors), response.Json);
            throw new AiOutputInvalidException(response.Json);
        }

        var unknownSources = DefineDataSourceRule.Link(output!, keptFeatureIds);
        if (unknownSources.Count > 0)
        {
            _logger.LogWarning("DEFINE analysis run {RunId} named data creators that do not exist: {Sources}",
                run.Id, string.Join(", ", unknownSources));
        }

        var cut = DefineSupportingRule.CutUnlinked(output!, keptFeatureIds);
        if (cut.Count > 0)
        {
            _logger.LogWarning("DEFINE analysis run {RunId} left supporting features unlinked, proposed for cutting: {Ids}",
                run.Id, string.Join(", ", cut));
        }

        CleanAcceptanceCriteriaAndQuestions(output!, input, run);

        return output!;
    }

    // The AI tends to call a feature it was handed back "committed". Only the committed list can say that, so a
    // feature that already exists keeps the origin it has.
    private static void KeepStoredOrigins(DefineAnalysisOutput output, IEnumerable<DefineExistingFeatureInput> existing)
    {
        foreach (var item in output.Features.Where(f => f.Origin == FeatureOrigin.FromCommittedList))
        {
            var stored = existing.FirstOrDefault(e => string.Equals(e.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (stored is not null)
            {
                item.Origin = stored.Origin;
            }
        }
    }

    // Done after validation, on an answer that is kept: what is cleaned here never makes an analysis fail.
    private void CleanAcceptanceCriteriaAndQuestions(DefineAnalysisOutput output, DefineAnalysisInput input, AiAnalysisRun run)
    {
        DropRepeatedEdgeCases(output, input.ExistingFeatures);

        var report = DefineAcceptanceCriteriaRules.Apply(
            output, input.VisionPrompt, input.CommittedFeatures.Select(f => f.Description));
        if (!report.IsClean)
        {
            _logger.LogWarning("DEFINE analysis run {RunId} acceptance criteria cleaned: {Report}", run.Id, report);
        }

        var droppedQuestions = DefineClarifyingQuestionRules.DropTechnical(output, input.VisionPrompt)
            + DefineClarifyingQuestionRules.Clean(output,
                (input.AnsweredQuestions?.Select(a => a.Question) ?? [])
                    .Concat(input.EarlierAnswers?.Select(a => a.Question) ?? []));
        if (droppedQuestions > 0)
        {
            _logger.LogWarning("DEFINE analysis run {RunId} left out {Count} clarifying questions.", run.Id, droppedQuestions);

            // GET reads the questions back from the stored answer, and can't know which ones were already answered.
            try
            {
                var stored = JsonNode.Parse(run.RawResponse!)!;
                stored["clarifying_questions"] = JsonSerializer.SerializeToNode(output.ClarifyingQuestions, AiJson.Options);
                run.RawResponse = stored.ToJsonString(AiJson.Options);
            }
            catch (ArgumentException ex)
            {
                // A repeated key in the answer: keep it as it came, cleaning never fails an analysis.
                _logger.LogWarning(ex, "DEFINE analysis run {RunId} kept its stored questions.", run.Id);
            }
        }
    }

    // Stored criteria already end with their edge case, and the AI often copies that line and then gives the case
    // again in other words. Criteria as long as the stored ones are taken to carry it, so the separate one is left out.
    // shortcut: compares line counts only, so an edge case given only in edge_cases can be lost; compare the text if that is seen.
    private static void DropRepeatedEdgeCases(DefineAnalysisOutput output, IEnumerable<DefineExistingFeatureInput> existing)
    {
        foreach (var item in output.Features)
        {
            var stored = existing.FirstOrDefault(e => string.Equals(e.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            if (stored?.AcceptanceCriteria is { } criteria && LineCount(item.AcceptanceCriteria) >= LineCount(criteria))
            {
                item.EdgeCases = [];
            }
        }
    }

    private static int LineCount(string? text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;

    private async Task RecordFailedRunAsync(AiAnalysisRun run, string errorMessage, string? rawResponse)
    {
        run.Succeeded = false;
        run.ErrorMessage = errorMessage;
        run.RawResponse = rawResponse;
        await _productDefinitionRepository.SaveChangesAsync();
    }

    // DEFINE step 5b. A first analysis is simply the case where only committed features exist and none is
    // regenerable, so one merge handles both.
    private async Task<List<RemovedDependencyDto>> ApplyOutputAsync(
        ProductDefinition productDefinition, List<Feature> features, DefineAnalysisOutput output,
        IReadOnlySet<string> answeredAbout)
    {
        productDefinition.LockedPersona = new LockedPersona
        {
            PrimaryPersona = output.Persona.PrimaryPersona,
            Reason = output.Persona.Reason,
            SupportingRoles = output.Persona.SupportingRoles
                .Select(role => new SupportingRole { Name = role.Name, Reason = role.Reason })
                .ToList()
        };
        productDefinition.Problem = output.ProblemSolution.Problem;
        productDefinition.Solution = output.ProblemSolution.Solution;

        var now = DateTime.UtcNow;
        var committedById = features
            .Where(f => f.Origin == FeatureOrigin.FromCommittedList)
            .ToDictionary(f => f.Id.ToString(), StringComparer.OrdinalIgnoreCase);
        var keptById = features
            .Where(f => !FeatureRegenerationPolicy.CanRegenerate(f))
            .ToDictionary(f => f.Id.ToString(), StringComparer.OrdinalIgnoreCase);
        var regenerableById = features
            .Where(FeatureRegenerationPolicy.CanRegenerate)
            .ToDictionary(f => f.Id.ToString(), StringComparer.OrdinalIgnoreCase);

        // Kept features are referenceable even when the AI leaves them out of its output.
        var featuresByAiId = new Dictionary<string, Feature>(keptById, StringComparer.OrdinalIgnoreCase);
        var position = productDefinition.NextFeaturePosition();

        foreach (var item in output.Features)
        {
            if (keptById.TryGetValue(item.Id, out var kept))
            {
                ApplyToKeptFeature(kept, item, committedById, answeredAbout.Contains(kept.Id.ToString()));
                kept.UpdatedAt = now;
                continue;
            }

            if (regenerableById.Remove(item.Id, out var regenerated))
            {
                ApplyAiContent(regenerated, item, committedById);
                regenerated.UpdatedAt = now;
                featuresByAiId[item.Id] = regenerated;
                continue;
            }

            var feature = new Feature
            {
                ProductDefinitionId = productDefinition.Id,
                Position = position++
            };
            ApplyAiContent(feature, item, committedById);
            await _productDefinitionRepository.AddFeatureAsync(feature);
            featuresByAiId[item.Id] = feature;
        }

        // Regenerable features the AI left out of this run are dropped.
        var droppedIds = regenerableById.Values.Select(f => f.Id).ToHashSet();
        var keptIds = keptById.Values.Select(f => f.Id).ToHashSet();

        var removedDependencies = await RebuildDependenciesAsync(features, featuresByAiId, output, keptIds, droppedIds);

        foreach (var dropped in regenerableById.Values)
        {
            _productDefinitionRepository.RemoveFeature(dropped);
        }

        return removedDependencies;
    }

    private static HashSet<string> ClaimedFeatureIds(DefineAnalysisOutput output, string answerId) =>
        (output.AnswerUses ?? [])
            .Where(u => string.Equals(u?.AnswerId, answerId, StringComparison.OrdinalIgnoreCase))
            .SelectMany(u => u.FeatureIds ?? [])
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    // What the AI says the answer changed, plus the feature the question named.
    private static HashSet<string> ConcernedFeatureIds(
        DefineAnalysisOutput output, IEnumerable<Feature> features, DefineAnsweredQuestionInput answer)
    {
        var ids = ClaimedFeatureIds(output, answer.Id);
        ids.UnionWith(features
            .Where(f => string.Equals(f.Name, answer.FeatureName, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Id.ToString()));
        return ids;
    }

    // Criteria the developer has decided on may be their own words, so they are only ever filled when empty.
    private static bool CanRewriteCriteria(Feature feature) => feature.AcceptanceCriteria is null || !feature.DevDecided;

    // Null when at least one feature took the answer (its criteria, or the AI cutting its own proposal) and none held
    // it back. Which features those are is the AI's word: the backend can't judge the meaning.
    private static UnappliedAnswerDto? ReportIfUnapplied(
        DefineAnsweredQuestionInput answer, IReadOnlySet<string> claimed, IEnumerable<string> concerned,
        IReadOnlyCollection<Feature> features, DefineAnalysisOutput output)
    {
        var used = false;
        var keptFeatures = new List<FeatureReferenceDto>();

        foreach (var id in concerned)
        {
            var item = output.Features.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));
            var written = Feature.NormalizeAcceptanceCriteria(item?.AcceptanceCriteria);
            var feature = features.FirstOrDefault(f => string.Equals(f.Id.ToString(), id, StringComparison.OrdinalIgnoreCase));
            if (written is null)
            {
                // Leaving out its own untouched proposal is how the AI applies an answer such as "no accounts".
                used |= item is null && feature is not null && claimed.Contains(id)
                    && FeatureRegenerationPolicy.CanRegenerate(feature);
                continue;
            }

            if (feature is null || CanRewriteCriteria(feature))
            {
                used |= claimed.Contains(id);
            }
            else if (feature.Status != FeatureStatus.Excluded)
            {
                if (SameCriteria(feature.AcceptanceCriteria!, written))
                {
                    used |= claimed.Contains(id);
                }
                // A name match the AI passed over for other features held nothing back.
                else if (claimed.Contains(id) || claimed.Count == 0)
                {
                    keptFeatures.Add(new FeatureReferenceDto(feature.Id, feature.Name));
                }
            }
        }

        return used && keptFeatures.Count == 0
            ? null
            : new UnappliedAnswerDto
            {
                Question = answer.Question,
                Answer = answer.Answer,
                FeatureName = answer.FeatureName,
                KeptFeatures = keptFeatures
            };
    }

    // The cleaning of an AI answer adds "- " and may turn "When" into "Khi": neither is a change of the criteria.
    private static bool SameCriteria(string stored, string written) =>
        CriteriaLines(stored).SequenceEqual(CriteriaLines(written), StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> CriteriaLines(string criteria) => criteria
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => line.TrimStart('-', '•', '*', ' '))
        .Select(line => line.StartsWith("When ", StringComparison.OrdinalIgnoreCase) ? line[5..]
            : line.StartsWith("Khi ", StringComparison.OrdinalIgnoreCase) ? line[4..]
            : line);

    // A kept feature keeps its content, origin and status. The AI may always re-assess it. It may also set the
    // role and flags until the developer has decided on the feature — except on a feature the AI has never
    // judged (e.g. a committed feature added and included since the last run), which still gets its role and
    // persona check.
    private static void ApplyToKeptFeature(
        Feature kept, DefineFeatureOutput item, IReadOnlyDictionary<string, Feature> committedById, bool answeredAbout)
    {
        var neverAssessed = kept.AiVerdict is null;

        kept.AiVerdict = item.AiAssessment.Verdict;
        kept.AiReason = item.AiAssessment.Reason;
        // Only fill gaps, even on a decided feature: a layer or acceptance criteria already there stay. The one
        // exception: an answer about a feature the developer has not decided on rewrites its criteria.
        kept.Layer ??= item.Layer;
        var criteria = Feature.NormalizeAcceptanceCriteria(item.AcceptanceCriteria);
        kept.AcceptanceCriteria = answeredAbout && CanRewriteCriteria(kept)
            ? criteria ?? kept.AcceptanceCriteria
            : kept.AcceptanceCriteria ?? criteria;

        if (kept.DevDecided && !neverAssessed)
        {
            return;
        }

        kept.Role = item.Role;

        if (kept.Origin == FeatureOrigin.FromCommittedList)
        {
            kept.PersonaConflict = item.PersonaConflict;
            kept.PersonaConflictReason = item.PersonaConflict ? item.PersonaConflictReason : null;
        }
        else
        {
            ApplyDuplicateFlag(kept, item, committedById);
        }
    }

    // A regenerated or new feature takes everything from the AI; its status is recomputed from DEFINE step 7.
    private static void ApplyAiContent(Feature feature, DefineFeatureOutput item, IReadOnlyDictionary<string, Feature> committedById)
    {
        var sources = new List<FeatureOrigin> { item.Origin };
        var origin = FeatureOriginPolicy.Resolve(sources);

        feature.Name = item.Name;
        feature.Description = item.Description;
        feature.Scope = item.Scope;
        feature.AcceptanceCriteria = Feature.NormalizeAcceptanceCriteria(item.AcceptanceCriteria);
        feature.Role = item.Role;
        feature.Layer = item.Layer;
        feature.Sources = sources;
        feature.Origin = origin;
        feature.AiVerdict = item.AiAssessment.Verdict;
        feature.AiReason = item.AiAssessment.Reason;
        feature.Status = FeatureStatusPolicy.DefaultFor(origin, item.AiAssessment.Verdict);
        ApplyDuplicateFlag(feature, item, committedById);
    }

    private static void ApplyDuplicateFlag(Feature feature, DefineFeatureOutput item, IReadOnlyDictionary<string, Feature> committedById)
    {
        feature.PossibleDuplicate = item.PossibleDuplicate;
        feature.DuplicateOfId = item.PossibleDuplicate ? committedById[item.DuplicateOf!].Id : null;
        feature.DuplicateReason = item.PossibleDuplicate ? item.DuplicateReason : null;
    }

    // Links between two kept features are the developer's graph and stay exactly as they are. Every other link
    // was proposed by the AI and is rebuilt from this run's output. Links pointing to a dropped feature are
    // reported so the developer can see what disappeared.
    private async Task<List<RemovedDependencyDto>> RebuildDependenciesAsync(
        List<Feature> existingFeatures,
        IReadOnlyDictionary<string, Feature> featuresByAiId,
        DefineAnalysisOutput output,
        HashSet<Guid> keptIds,
        HashSet<Guid> droppedIds)
    {
        var proposedLinks = new Dictionary<(Guid FeatureId, Guid PrerequisiteId), string>();
        foreach (var item in output.Features)
        {
            var featureId = featuresByAiId[item.Id].Id;
            foreach (var dependency in item.DependsOn)
            {
                var prerequisiteId = featuresByAiId[dependency.FeatureId].Id;
                if (featureId != prerequisiteId && !(keptIds.Contains(featureId) && keptIds.Contains(prerequisiteId)))
                {
                    proposedLinks.TryAdd((featureId, prerequisiteId), dependency.Reason);
                }
            }
        }

        BreakCycles(
            proposedLinks,
            existingFeatures.SelectMany(f => f.Dependencies)
                .Where(d => keptIds.Contains(d.FeatureId) && keptIds.Contains(d.DependsOnFeatureId)),
            featuresByAiId.Values.ToDictionary(f => f.Id, f => f.Role));

        var namesById = existingFeatures.ToDictionary(f => f.Id, f => f.Name);
        var removedDependencies = new List<RemovedDependencyDto>();

        foreach (var link in existingFeatures.SelectMany(f => f.Dependencies).ToList())
        {
            if (keptIds.Contains(link.FeatureId) && keptIds.Contains(link.DependsOnFeatureId))
            {
                continue;
            }

            // Re-proposed links are updated in place rather than deleted and re-inserted.
            if (proposedLinks.Remove((link.FeatureId, link.DependsOnFeatureId), out var reason))
            {
                link.Reason = reason;
                continue;
            }

            if (!droppedIds.Contains(link.FeatureId) && droppedIds.Contains(link.DependsOnFeatureId))
            {
                removedDependencies.Add(new RemovedDependencyDto(
                    link.FeatureId, namesById[link.FeatureId], namesById[link.DependsOnFeatureId]));
            }

            _productDefinitionRepository.RemoveDependency(link);
        }

        foreach (var ((featureId, prerequisiteId), reason) in proposedLinks)
        {
            await _productDefinitionRepository.AddDependencyAsync(new FeatureDependency
            {
                FeatureId = featureId,
                DependsOnFeatureId = prerequisiteId,
                Reason = reason
            });
        }

        return removedDependencies;
    }

    // The AI sometimes links two features both ways, which would keep the definition from ever being ready. Only its
    // own links are cut; the ones between kept features are the developer's.
    private static void BreakCycles(
        Dictionary<(Guid FeatureId, Guid PrerequisiteId), string> proposedLinks,
        IEnumerable<FeatureDependency> keptLinks,
        IReadOnlyDictionary<Guid, FeatureRole?> roles)
    {
        var kept = keptLinks.Select(d => (FeatureId: d.FeatureId, PrerequisiteId: d.DependsOnFeatureId)).ToList();

        while (true)
        {
            var graph = proposedLinks.Keys.Concat(kept)
                .GroupBy(l => l.FeatureId)
                .ToDictionary(g => g.Key, g => g.Select(l => l.PrerequisiteId).ToList());
            var cycle = FeatureDependencyGraph.FindCycle(graph);
            var pairs = cycle.Zip(cycle.Skip(1)).ToList();
            if (pairs.Count == 0)
            {
                return;
            }

            var cuttable = pairs.Where(proposedLinks.ContainsKey).ToList();
            if (cuttable.Count == 0)
            {
                // A cycle of kept links only: set it aside and look for the AI's own.
                kept.RemoveAll(l => l == pairs[0]);
                continue;
            }

            // shortcut: keeps "the supporting role handles what the primary user made" (a receptionist confirms a
            // booking). The opposite case linked both ways would keep the wrong one; the developer can relink it.
            var cut = cuttable.FindIndex(l => roles.GetValueOrDefault(l.First) == FeatureRole.Primary
                && roles.GetValueOrDefault(l.Second) == FeatureRole.Supporting);
            proposedLinks.Remove(cuttable[cut < 0 ? cuttable.Count - 1 : cut]);
        }
    }

    private static DefineExistingFeatureInput ToExistingFeatureInput(Feature feature) => new()
    {
        Id = feature.Id.ToString(),
        Name = feature.Name,
        Description = feature.Description,
        Scope = feature.Scope,
        AcceptanceCriteria = feature.AcceptanceCriteria,
        Role = feature.Role,
        Origin = feature.Origin,
        Status = feature.Status,
        AiVerdict = feature.AiVerdict,
        CanRegenerate = FeatureRegenerationPolicy.CanRegenerate(feature),
        DependsOn = feature.Dependencies
            .Select(d => new DefineDependencyOutput { FeatureId = d.DependsOnFeatureId.ToString(), Reason = d.Reason ?? string.Empty })
            .ToList()
    };

    private static List<DefineAnsweredQuestionInput>? ToAnsweredQuestionsInput(IEnumerable<AnsweredQuestionDto?>? answered)
    {
        var questions = (answered ?? [])
            .OfType<AnsweredQuestionDto>()
            .Select((a, index) => new DefineAnsweredQuestionInput
            {
                Id = $"a{index + 1}",
                Question = a.Question.Trim(),
                Answer = a.Answer.Trim(),
                FeatureName = string.IsNullOrWhiteSpace(a.FeatureName) ? null : a.FeatureName.Trim()
            })
            .ToList();

        return questions.Count == 0 ? null : questions;
    }

    private static bool SameQuestion(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static List<DefineEarlierAnswerInput>? ToEarlierAnswersInput(
        IEnumerable<AnsweredQuestion> stored, IReadOnlyCollection<DefineAnsweredQuestionInput>? answeredNow)
    {
        var earlier = stored
            .Where(s => s.Answer is not null && !(answeredNow ?? []).Any(a => SameQuestion(a.Question, s.Question)))
            .Select(s => new DefineEarlierAnswerInput { Question = s.Question, Answer = s.Answer!, FeatureName = s.FeatureName })
            .ToList();

        return earlier.Count == 0 ? null : earlier;
    }

    // Skips of this run first, then the stored ones; an answered question is no longer open.
    private static List<string>? ToSkippedInput(
        IReadOnlyCollection<AnsweredQuestion> stored, IReadOnlyCollection<DefineAnsweredQuestionInput>? answeredNow,
        IEnumerable<string> skippedNow)
    {
        var answered = stored.Where(s => s.Answer is not null).Select(s => s.Question)
            .Concat((answeredNow ?? []).Select(a => a.Question))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var skipped = skippedNow
            .Concat(stored.Where(s => s.Answer is null).Select(s => s.Question))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(q => !answered.Contains(q))
            .Take(DefineClarifyingQuestionRules.MaxQuestions)
            .ToList();

        return skipped.Count == 0 ? null : skipped;
    }

    // A new answer replaces whatever was stored for its question; a skip never erases anything.
    private static List<AnsweredQuestion> MergeAnswers(
        IEnumerable<AnsweredQuestion> stored, IEnumerable<DefineAnsweredQuestionInput> answeredNow,
        IEnumerable<string> skippedNow, DateTime now)
    {
        // New objects throughout: EF keys the items of a JSON list by position, so reused ones can't be reordered.
        var merged = stored
            .Select(s => new AnsweredQuestion
            {
                Question = s.Question, Answer = s.Answer, FeatureName = s.FeatureName, AnsweredAt = s.AnsweredAt
            })
            .ToList();

        foreach (var answer in answeredNow)
        {
            merged.RemoveAll(m => SameQuestion(m.Question, answer.Question));
            merged.Add(new AnsweredQuestion
            {
                Question = answer.Question, Answer = answer.Answer, FeatureName = answer.FeatureName, AnsweredAt = now
            });
        }

        foreach (var question in skippedNow.Where(q => !merged.Any(m => SameQuestion(m.Question, q))))
        {
            merged.Add(new AnsweredQuestion { Question = question, AnsweredAt = now });
        }

        // Over the limit the oldest skips go first, so a skip never pushes out an answer.
        var excess = Math.Max(0, merged.Count - AiAnalysisRunConstraints.StoredQuestionsMaxCount);
        var dropped = merged.OrderBy(m => m.Answer is not null).Take(excess).ToHashSet();
        return merged.Where(m => !dropped.Contains(m)).ToList();
    }

    private static DefinePersona? ToPersonaInput(LockedPersona? persona) => persona is null
        ? null
        : new DefinePersona
        {
            PrimaryPersona = persona.PrimaryPersona,
            Reason = persona.Reason,
            SupportingRoles = persona.SupportingRoles
                .Select(role => new DefineSupportingRole { Name = role.Name, Reason = role.Reason })
                .ToList()
        };
}
