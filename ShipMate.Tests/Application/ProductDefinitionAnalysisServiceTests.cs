using System.Text.Json;
using AutoMapper;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ShipMate.Application.Ai;
using ShipMate.Application.Ai.Define;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Tests.Application;

// DEFINE M3 (first analysis) and M8 (re-analysis). The AI is replaced by a scripted answer, so no tokens are spent.
public class ProductDefinitionAnalysisServiceTests
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly IWorkspaceAccessGuard _guard = TestGuard.Create();
    private readonly IAiGateway _ai = Substitute.For<IAiGateway>();
    private AiJsonRequest? _lastRequest;

    public ProductDefinitionAnalysisServiceTests()
    {
        _guard.GetWorkspaceAsManagerAsync(_userId, _workspaceId)
            .Returns(new Workspace { VisionPrompt = "Bệnh nhân tự đặt lịch khám online" });
    }

    private InMemoryDefinitions Repository(ProductDefinition definition, bool analyzedBefore) => new(definition, analyzedBefore);

    private ProductDefinitionAnalysisService Service(InMemoryDefinitions repository) =>
        new(repository, _guard, _ai, Substitute.For<IMapper>(), Substitute.For<ILogger<ProductDefinitionAnalysisService>>());

    private void AiAnswers(DefineAnalysisOutput output) => AiAnswersJson(JsonSerializer.Serialize(output, AiJson.Options));

    private void AiAnswersJson(string json) =>
        _ai.GenerateJsonAsync(Arg.Do<AiJsonRequest>(r => _lastRequest = r), Arg.Any<CancellationToken>())
            .Returns(new AiJsonResponse { Json = json, Model = "fake-model" });

    private Task<AnalyzeProductDefinitionResponse> Analyze(InMemoryDefinitions repository, AnalyzeProductDefinitionRequest? request = null) =>
        Service(repository).AnalyzeAsync(_userId, _workspaceId, request);

    private static DefineFeatureOutput Item(
        string id,
        string name,
        FeatureOrigin origin = FeatureOrigin.FromAi,
        FeatureRole role = FeatureRole.Primary,
        AiVerdict verdict = AiVerdict.Required,
        params string[] dependsOn) => new()
    {
        Id = id,
        Name = name,
        Description = $"{name} (AI)",
        Scope = "scope",
        Role = role,
        Origin = origin,
        AiAssessment = new DefineAiAssessmentOutput { Verdict = verdict, Reason = "AI reason" },
        DependsOn = dependsOn.Select(d => new DefineDependencyOutput { FeatureId = d, Reason = $"needs {d}" }).ToList()
    };

    private static DefineAnalysisOutput Output(params DefineFeatureOutput[] features) => new()
    {
        Persona = new DefinePersona
        {
            PrimaryPersona = "Bệnh nhân",
            Reason = "đặt lịch",
            SupportingRoles = [new DefineSupportingRole { Name = "Bác sĩ", Reason = "tạo lịch" }]
        },
        ProblemSolution = new DefineProblemSolutionOutput { Problem = "gọi điện mất thời gian", Solution = "đặt lịch online" },
        Features = features.ToList()
    };

    private static string Id(Feature feature) => feature.Id.ToString();

    // ---------- First analysis ----------

    // BE-2c (E1): the AI no longer says which side a feature is; a missing side must not read as the first one.
    [Fact]
    public async Task AFeatureFromTheAi_HasNoSide()
    {
        var definition = TestData.Definition();
        AiAnswersJson("""
            { "persona": { "primary_persona": "Bệnh nhân", "reason": "r", "supporting_roles": [] },
              "problem_solution": { "problem": "p", "solution": "s" },
              "features": [ { "id": "n1", "name": "Đặt lịch khám", "description": "d", "scope": "s",
                "acceptance_criteria": "When tôi đặt lịch, tôi thấy mã.", "edge_cases": [], "role": "primary",
                "origin": "from_ai", "ai_assessment": { "verdict": "required", "reason": "r" },
                "possible_duplicate": false, "persona_conflict": false, "depends_on": [] } ],
              "clarifying_questions": [] }
            """);

        await Analyze(Repository(definition, analyzedBefore: false));

        Assert.Null(Assert.Single(definition.Features).Layer);
    }

    [Fact]
    public async Task FirstAnalysis_KeepsTheCommittedContent_AndCreatesTheAiFeaturesWithTheirDefaultStatus()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        committed.Role = null;
        var definition = TestData.Definition(committed);
        var repository = Repository(definition, analyzedBefore: false);

        var committedItem = Item(Id(committed), "Tên AI đổi", FeatureOrigin.FromCommittedList, dependsOn: "n1");
        committedItem.PersonaConflict = true;
        committedItem.PersonaConflictReason = "lệch persona";
        AiAnswers(Output(
            committedItem,
            Item("n1", "Quản lý lịch bác sĩ", FeatureOrigin.FromCustomerMentioned, FeatureRole.Supporting),
            Item("n2", "Đăng nhập"),
            Item("n3", "Chat", verdict: AiVerdict.NotRequired)));

        await Analyze(repository);

        // Committed feature: content and status as the developer entered them; role and persona check from the AI.
        Assert.Equal("Đặt lịch khám", committed.Name);
        Assert.Equal(FeatureStatus.PendingConfirmation, committed.Status);
        Assert.Equal(FeatureRole.Primary, committed.Role);
        Assert.True(committed.PersonaConflict);
        Assert.Equal("lệch persona", committed.PersonaConflictReason);

        // New features: status from DEFINE step 7, sources = [origin].
        var byName = definition.Features.ToDictionary(f => f.Name);
        Assert.Equal(4, byName.Count);
        Assert.Equal(FeatureStatus.PendingConfirmation, byName["Quản lý lịch bác sĩ"].Status);
        Assert.Equal(FeatureStatus.Included, byName["Đăng nhập"].Status);
        Assert.Equal(FeatureStatus.Excluded, byName["Chat"].Status);
        Assert.Equal([FeatureOrigin.FromAi], byName["Đăng nhập"].Sources);

        // AI ids are mapped to the saved features.
        var link = Assert.Single(repository.AddedDependencies);
        Assert.Equal(committed.Id, link.FeatureId);
        Assert.Equal(byName["Quản lý lịch bác sĩ"].Id, link.DependsOnFeatureId);
        Assert.Equal("needs n1", link.Reason);

        // Persona, problem/solution and the run are saved.
        Assert.Equal("Bệnh nhân", definition.LockedPersona!.PrimaryPersona);
        Assert.Equal("Bác sĩ", Assert.Single(definition.LockedPersona.SupportingRoles).Name);
        Assert.Equal("đặt lịch online", definition.Solution);
        var run = Assert.Single(repository.Runs);
        Assert.True(run.Succeeded);
        Assert.Equal("fake-model", run.Model);
        Assert.Equal("Bệnh nhân tự đặt lịch khám online", run.VisionPromptSnapshot);
        Assert.NotNull(run.RawResponse);
        Assert.True(repository.Saves > 0);
    }

    [Fact]
    public async Task FirstAnalysis_DuplicateFlagPointsToTheCommittedFeature()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        var definition = TestData.Definition(committed);
        var repository = Repository(definition, analyzedBefore: false);
        var duplicate = Item("n1", "Đặt lịch hẹn");
        duplicate.PossibleDuplicate = true;
        duplicate.DuplicateOf = Id(committed);
        duplicate.DuplicateReason = "cùng chức năng";
        AiAnswers(Output(Item(Id(committed), "x", FeatureOrigin.FromCommittedList), duplicate));

        await Analyze(repository);

        var saved = definition.Features.Single(f => f.Name == "Đặt lịch hẹn");
        Assert.True(saved.PossibleDuplicate);
        Assert.Equal(committed.Id, saved.DuplicateOfId);
        Assert.Equal("cùng chức năng", saved.DuplicateReason);
    }

    [Fact]
    public async Task FirstAnalysis_SendsNoExistingFeaturesOrPersona()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        var repository = Repository(TestData.Definition(committed), analyzedBefore: false);
        AiAnswers(Output(Item(Id(committed), "x", FeatureOrigin.FromCommittedList)));

        await Analyze(repository);

        var input = JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;
        Assert.Equal("Đặt lịch khám", Assert.Single(input.CommittedFeatures).Name);
        Assert.Empty(input.ExistingFeatures);
        Assert.Null(input.CurrentPersona);
    }

    // ---------- Invalid AI results: nothing saved, but the run is recorded ----------

    [Fact]
    public async Task MalformedJson_IsRejected_AndOnlyTheFailedRunIsKept()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        committed.Role = null;
        var definition = TestData.Definition(committed);
        var repository = Repository(definition, analyzedBefore: false);
        AiAnswersJson("{ not json");

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Analyze(repository));

        var run = Assert.Single(repository.Runs);
        Assert.False(run.Succeeded);
        Assert.Contains("malformed JSON", run.ErrorMessage);
        Assert.Equal("{ not json", run.RawResponse);
        Assert.Single(definition.Features);
        Assert.Null(definition.LockedPersona);
        Assert.Null(committed.Role);
    }

    [Fact]
    public async Task OutputBreakingASpecRule_IsRejected_WithTheReasonOnTheRun()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        var definition = TestData.Definition(committed);
        var repository = Repository(definition, analyzedBefore: false);
        AiAnswers(Output(
            Item(Id(committed), "x", FeatureOrigin.FromCommittedList),
            Item("n1", "Bác sĩ tạo lịch", dependsOn: "ghost")));

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Analyze(repository));

        Assert.Contains("Feature 'n1' depends on unknown feature 'ghost'", Assert.Single(repository.Runs).ErrorMessage);
        Assert.Single(definition.Features);
        Assert.Empty(repository.AddedDependencies);
    }

    [Fact]
    public async Task UnlinkedSupportingFeature_IsSavedAsProposedForCutting_NotRejected()
    {
        var definition = TestData.Definition();
        var repository = Repository(definition, analyzedBefore: false);
        AiAnswers(Output(
            Item("n1", "Đặt lịch"),
            Item("n2", "Báo cáo cho bác sĩ", role: FeatureRole.Supporting)));

        await Analyze(repository);

        var report = definition.Features.Single(f => f.Name == "Báo cáo cho bác sĩ");
        Assert.Equal(AiVerdict.NotRequired, report.AiVerdict);
        Assert.Equal(FeatureStatus.Excluded, report.Status);
        Assert.StartsWith(DefineSupportingRule.CutReason, report.AiReason);
        Assert.True(Assert.Single(repository.Runs).Succeeded);
    }

    [Fact]
    public async Task AiRateLimited_IsRecordedOnTheRunAndRethrown()
    {
        var repository = Repository(TestData.Definition(), analyzedBefore: false);
        _ai.GenerateJsonAsync(Arg.Any<AiJsonRequest>(), Arg.Any<CancellationToken>()).Throws(new AiRateLimitedException());

        await Assert.ThrowsAsync<AiRateLimitedException>(() => Analyze(repository));

        var run = Assert.Single(repository.Runs);
        Assert.False(run.Succeeded);
        Assert.Equal("AI_RATE_LIMITED", run.ErrorMessage);
    }

    // ---------- Re-analysis (DEFINE step 5b) ----------

    [Fact]
    public async Task Reanalysis_SendsTheCurrentStateAndTheDevelopersInstruction()
    {
        var aiFeature = TestData.Feature("Đăng nhập");
        var definition = TestData.Definition(aiFeature);
        definition.LockedPersona = new() { PrimaryPersona = "Bệnh nhân cũ", Reason = "r" };
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(Item(Id(aiFeature), "Đăng nhập")));

        await Analyze(repository, new AnalyzeProductDefinitionRequest { Instruction = "bỏ thanh toán", ReassessPersona = true });

        var input = JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;
        var existing = Assert.Single(input.ExistingFeatures);
        Assert.True(existing.CanRegenerate);
        Assert.Equal("Bệnh nhân cũ", input.CurrentPersona!.PrimaryPersona);
        Assert.Equal("bỏ thanh toán", input.Instruction);
        Assert.True(input.ReassessPersona);
    }

    [Fact]
    public async Task Reanalysis_RegeneratesUntouchedAiFeaturesInPlace_AndDropsTheOnesLeftOut()
    {
        var regenerated = TestData.Feature("Đăng nhập", position: 0);
        var leftOut = TestData.Feature("Chat", position: 1);
        var definition = TestData.Definition(regenerated, leftOut);
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(Item(Id(regenerated), "Đăng nhập bằng Google")));

        await Analyze(repository);

        var only = Assert.Single(definition.Features);
        Assert.Same(regenerated, only);
        Assert.Equal("Đăng nhập bằng Google", regenerated.Name);
        Assert.Contains(leftOut, repository.RemovedFeatures);
    }

    [Fact]
    public async Task Reanalysis_LinkToADroppedFeatureIsRemovedAndReported()
    {
        var dropped = TestData.Feature("Thanh toán");
        var kept = TestData.Feature("Nhắc lịch", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        TestData.DependsOn(kept, dropped);
        var definition = TestData.Definition(dropped, kept);
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(Item(Id(kept), "Nhắc lịch", FeatureOrigin.FromCustomerMentioned)));

        var response = await Analyze(repository);

        var removed = Assert.Single(response.RemovedDependencies);
        Assert.Equal(kept.Id, removed.FeatureId);
        Assert.Equal("Thanh toán", removed.RemovedPrerequisiteName);
        Assert.Empty(kept.Dependencies);
    }

    // The real AI tends to call every feature it is handed back "committed".
    [Fact]
    public async Task Reanalysis_AnExistingFeatureTheAiCallsCommitted_KeepsItsOrigin()
    {
        var kept = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCustomerMentioned);
        var untouched = TestData.Feature("Đăng nhập", position: 1);
        var definition = TestData.Definition(kept, untouched);
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(
            Item(Id(kept), kept.Name, FeatureOrigin.FromCommittedList),
            Item(Id(untouched), untouched.Name, FeatureOrigin.FromCommittedList)));

        await Analyze(repository);

        Assert.Equal(FeatureOrigin.FromCustomerMentioned, kept.Origin);
        Assert.Equal(FeatureOrigin.FromAi, untouched.Origin);
        Assert.True(Assert.Single(repository.Runs).Succeeded);
    }

    [Fact]
    public async Task Reanalysis_DecidedFeature_OnlyGetsANewAssessment()
    {
        var decided = TestData.Feature("Đăng nhập", status: FeatureStatus.Excluded, verdict: AiVerdict.Required);
        decided.DevDecided = true;
        var definition = TestData.Definition(decided);
        var repository = Repository(definition, analyzedBefore: true);
        var item = Item(Id(decided), "Tên khác", role: FeatureRole.Supporting, verdict: AiVerdict.NotRequired);
        AiAnswers(Output(item, Item("p1", "Trang chủ", dependsOn: Id(decided))));

        await Analyze(repository);

        Assert.Equal("Đăng nhập", decided.Name);
        Assert.Equal(FeatureStatus.Excluded, decided.Status);
        Assert.Equal(FeatureRole.Primary, decided.Role);
        Assert.Equal(AiVerdict.NotRequired, decided.AiVerdict);
        Assert.Equal("AI reason", decided.AiReason);
    }

    [Fact]
    public async Task Reanalysis_DecidedCommittedFeatureNeverAssessed_StillGetsRoleAndPersonaCheck()
    {
        var addedLater = TestData.Feature("Hồ sơ bệnh án", FeatureOrigin.FromCommittedList, FeatureStatus.Included, verdict: null);
        addedLater.Role = null;
        addedLater.DevDecided = true;
        var definition = TestData.Definition(addedLater);
        var repository = Repository(definition, analyzedBefore: true);
        var item = Item(Id(addedLater), "x", FeatureOrigin.FromCommittedList);
        item.PersonaConflict = true;
        item.PersonaConflictReason = "phục vụ bác sĩ";
        AiAnswers(Output(item));

        await Analyze(repository);

        Assert.Equal(FeatureRole.Primary, addedLater.Role);
        Assert.True(addedLater.PersonaConflict);
        Assert.Equal(FeatureStatus.Included, addedLater.Status);
    }

    [Fact]
    public async Task Reanalysis_KeptFeatureLeftOutByTheAi_Stays()
    {
        var kept = TestData.Feature("Thanh toán", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        var aiFeature = TestData.Feature("Đăng nhập");
        var definition = TestData.Definition(kept, aiFeature);
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(Item(Id(aiFeature), "Đăng nhập")));

        await Analyze(repository);

        Assert.Contains(kept, definition.Features);
        Assert.DoesNotContain(kept, repository.RemovedFeatures);
    }

    [Fact]
    public async Task Reanalysis_LinksBetweenKeptFeaturesStayAsTheDeveloperLeftThem()
    {
        var booking = TestData.Feature("Đặt lịch", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        var schedule = TestData.Feature("Lịch bác sĩ", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        TestData.DependsOn(booking, schedule);
        var definition = TestData.Definition(booking, schedule);
        var repository = Repository(definition, analyzedBefore: true);
        // The AI drops the developer's link and proposes the reverse one; neither is applied.
        AiAnswers(Output(
            Item(Id(booking), "Đặt lịch", FeatureOrigin.FromCustomerMentioned),
            Item(Id(schedule), "Lịch bác sĩ", FeatureOrigin.FromCustomerMentioned, dependsOn: Id(booking))));

        await Analyze(repository);

        var link = Assert.Single(booking.Dependencies);
        Assert.Equal(schedule.Id, link.DependsOnFeatureId);
        Assert.Empty(schedule.Dependencies);
        Assert.Empty(repository.AddedDependencies);
        Assert.Empty(repository.RemovedDependencies);
    }

    [Fact]
    public async Task Reanalysis_ReadyDefinitionGoesBackToDraft()
    {
        var aiFeature = TestData.Feature("Đăng nhập");
        var definition = TestData.Definition(aiFeature);
        definition.Status = ProductDefinitionStatus.ReadyForLock;
        var repository = Repository(definition, analyzedBefore: true);
        AiAnswers(Output(Item(Id(aiFeature), "Đăng nhập")));

        await Analyze(repository);

        Assert.Equal(ProductDefinitionStatus.Draft, definition.Status);
    }

    /// <summary>Keeps features and links in memory the way EF tracks them, and records what was added or removed.</summary>

    // BE-2c: sides are gone from DEFINE. An older feature keeps the side it had; nothing about sides is sent or asked.
    [Fact]
    public async Task Reanalysis_AnOlderFeatureKeepsItsSide_AndNoSideIsSentOrAsked()
    {
        var labelled = TestData.Feature("b", FeatureOrigin.FromCommittedList, layer: FeatureLayer.Frontend);
        labelled.DevDecided = true;
        var definition = TestData.Definition(labelled);
        AiAnswers(Output(Item(Id(labelled), "b", FeatureOrigin.FromCommittedList)));

        await Analyze(Repository(definition, analyzedBefore: true));

        Assert.Equal(FeatureLayer.Frontend, labelled.Layer);
        Assert.DoesNotContain("\"layer\"", _lastRequest!.UserPrompt);
        Assert.DoesNotContain("\"layer\"", _lastRequest.JsonSchema);
        Assert.DoesNotContain("other_side", _lastRequest.JsonSchema);
        Assert.DoesNotContain("work_plan", _lastRequest.JsonSchema);
    }

    // ---------- Acceptance criteria and clarifying questions (BE-2b) ----------

    [Fact]
    public async Task FirstAnalysis_SavesTheCleanedAcceptanceCriteria_OfCommittedAndNewFeatures()
    {
        var committed = TestData.Feature("Đặt lịch khám", FeatureOrigin.FromCommittedList, FeatureStatus.PendingConfirmation, verdict: null);
        var definition = TestData.Definition(committed);
        var committedItem = Item(Id(committed), "Đặt lịch khám", FeatureOrigin.FromCommittedList);
        committedItem.AcceptanceCriteria = "When tôi chọn giờ trống và bấm đặt, tôi thấy mã lịch hẹn.";
        committedItem.EdgeCases = [new DefineEdgeCaseOutput { Kind = DefineEdgeCaseKind.Unavailable, Text = "When giờ vừa có người đặt, tôi thấy báo hết chỗ." }];
        var added = Item("n1", "Xem giờ trống");
        added.AcceptanceCriteria = "Khi tôi chọn ngày, tôi thấy các giờ còn trống.";
        AiAnswers(Output(committedItem, added));

        await Analyze(Repository(definition, analyzedBefore: false));

        Assert.Equal(
            "- Khi tôi chọn giờ trống và bấm đặt, tôi thấy mã lịch hẹn.\n- Khi giờ vừa có người đặt, tôi thấy báo hết chỗ.",
            committed.AcceptanceCriteria);
        Assert.Equal("- Khi tôi chọn ngày, tôi thấy các giờ còn trống.",
            definition.Features.Single(f => f.Name == "Xem giờ trống").AcceptanceCriteria);
    }

    [Fact]
    public async Task AFeatureTheAiWroteNoCriteriaFor_HasNone()
    {
        var definition = TestData.Definition();
        AiAnswers(Output(Item("n1", "Xem giờ trống")));

        await Analyze(Repository(definition, analyzedBefore: false));

        Assert.Null(Assert.Single(definition.Features).AcceptanceCriteria);
    }

    // Answering a question is how the developer changes criteria, unless they have already decided on the feature.
    [Theory]
    [InlineData(false, "When tôi nhập họ tên và bấm đặt, tôi thấy mã.", "- Khi tôi nhập họ tên và bấm đặt, tôi thấy mã.")]
    [InlineData(true, "When tôi nhập họ tên và bấm đặt, tôi thấy mã.", "- When tôi đặt lịch, tôi thấy mã.")]
    [InlineData(false, "", "- When tôi đặt lịch, tôi thấy mã.")]
    public async Task Reanalysis_AnswersAboutAKeptFeature_ReachItsCriteriaUntilTheDeveloperDecides(
        bool decided, string fromAi, string expected)
    {
        var asked = TestData.Feature("Đặt lịch", FeatureOrigin.FromCustomerMentioned);
        asked.AcceptanceCriteria = "- When tôi đặt lịch, tôi thấy mã.";
        asked.DevDecided = decided;
        var other = TestData.Feature("Xem giờ", FeatureOrigin.FromCustomerMentioned);
        other.AcceptanceCriteria = "- When tôi chọn ngày, tôi thấy giờ trống.";
        var definition = TestData.Definition(asked, other);
        var first = Item(Id(asked), "Đặt lịch", FeatureOrigin.FromCustomerMentioned);
        first.AcceptanceCriteria = fromAi;
        var second = Item(Id(other), "Xem giờ", FeatureOrigin.FromCustomerMentioned);
        second.AcceptanceCriteria = "When tôi chọn tuần, tôi thấy giờ trống.";
        AiAnswers(Output(first, second));

        await Analyze(Repository(definition, analyzedBefore: true), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Cần gì?", Answer = "Họ tên", FeatureName = "đặt lịch" }]
        });

        Assert.Equal(expected, asked.AcceptanceCriteria);
        Assert.Equal("- When tôi chọn ngày, tôi thấy giờ trống.", other.AcceptanceCriteria);
    }

    // The stored criteria end with their edge case; the AI may copy it and give it again in other words.
    [Theory]
    [InlineData("When tôi nhập tên, tôi thấy mã.\nWhen giờ đã có người đặt, tôi thấy báo.",
        "- Khi tôi nhập tên, tôi thấy mã.\n- Khi giờ đã có người đặt, tôi thấy báo.")]
    [InlineData("When tôi nhập tên, tôi thấy mã.",
        "- Khi tôi nhập tên, tôi thấy mã.\n- Khi giờ vừa bị đặt mất, tôi thấy báo.")]
    public async Task Reanalysis_TheStoredEdgeCase_IsNotSavedTwice(string fromAi, string expected)
    {
        var asked = TestData.Feature("Đặt lịch", FeatureOrigin.FromCustomerMentioned);
        asked.AcceptanceCriteria = "- When tôi đặt lịch, tôi thấy mã.\n- When giờ đã có người đặt, tôi thấy báo.";
        var definition = TestData.Definition(asked);
        var item = Item(Id(asked), "Đặt lịch", FeatureOrigin.FromCustomerMentioned);
        item.AcceptanceCriteria = fromAi;
        item.EdgeCases = [new DefineEdgeCaseOutput { Kind = DefineEdgeCaseKind.Unavailable, Text = "When giờ vừa bị đặt mất, tôi thấy báo." }];
        AiAnswers(Output(item));

        await Analyze(Repository(definition, analyzedBefore: true), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Cần gì?", Answer = "Tên", FeatureName = "Đặt lịch" }]
        });

        Assert.Equal(expected, asked.AcceptanceCriteria);
    }

    // Without an answer about it, what the developer has (or the AI wrote before) stays; the AI only fills gaps.
    [Fact]
    public async Task Reanalysis_AKeptFeatureKeepsItsCriteria_AndOneWithoutGetsTheAis()
    {
        var withCriteria = TestData.Feature("Đặt lịch", FeatureOrigin.FromCommittedList);
        withCriteria.AcceptanceCriteria = "- When tôi đặt lịch, tôi thấy mã.";
        var without = TestData.Feature("Xem giờ", FeatureOrigin.FromCommittedList);
        var definition = TestData.Definition(withCriteria, without);
        var first = Item(Id(withCriteria), "Đặt lịch", FeatureOrigin.FromCommittedList);
        first.AcceptanceCriteria = "When tôi đặt lịch trước 2 giờ, tôi thấy mã.";
        var second = Item(Id(without), "Xem giờ", FeatureOrigin.FromCommittedList);
        second.AcceptanceCriteria = "When tôi chọn ngày, tôi thấy giờ trống.";
        AiAnswers(Output(first, second));

        await Analyze(Repository(definition, analyzedBefore: true));

        Assert.Equal("- When tôi đặt lịch, tôi thấy mã.", withCriteria.AcceptanceCriteria);
        Assert.Equal("- Khi tôi chọn ngày, tôi thấy giờ trống.", without.AcceptanceCriteria);
    }

    [Fact]
    public async Task Reanalysis_AnUntouchedAiFeature_GetsTheNewCriteria()
    {
        var untouched = TestData.Feature("Nhắc lịch");
        untouched.AcceptanceCriteria = "- When tới ngày khám, tôi nhận tin nhắc.";
        var definition = TestData.Definition(untouched);
        var item = Item(Id(untouched), "Nhắc lịch");
        item.AcceptanceCriteria = "When còn 15 phút tới giờ khám, tôi nhận tin nhắc.";
        AiAnswers(Output(item));

        await Analyze(Repository(definition, analyzedBefore: true));

        Assert.Equal("- Khi còn 15 phút tới giờ khám, tôi nhận tin nhắc.", untouched.AcceptanceCriteria);
    }

    [Fact]
    public async Task Reanalysis_SendsTheCurrentCriteria()
    {
        var feature = TestData.Feature("Nhắc lịch");
        feature.AcceptanceCriteria = "- When tới ngày khám, tôi nhận tin nhắc.";
        var definition = TestData.Definition(feature);
        AiAnswers(Output(Item(Id(feature), "Nhắc lịch")));

        await Analyze(Repository(definition, analyzedBefore: true));

        var input = JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;
        Assert.Equal("- When tới ngày khám, tôi nhận tin nhắc.", Assert.Single(input.ExistingFeatures).AcceptanceCriteria);
    }

    [Fact]
    public async Task AnsweredQuestions_AreSentToTheAi_TogetherWithTheInstruction()
    {
        var definition = TestData.Definition();
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: false), new AnalyzeProductDefinitionRequest
        {
            Instruction = "ưu tiên điện thoại",
            AnsweredQuestions =
            [
                new AnsweredQuestionDto { Question = " Có cần tài khoản không? ", Answer = " Có, bằng số điện thoại ", FeatureName = "Đặt lịch" },
                new AnsweredQuestionDto { Question = "Huỷ trước bao lâu?", Answer = "1 ngày", FeatureName = "  " }
            ]
        });

        var input = JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;
        Assert.Equal("ưu tiên điện thoại", input.Instruction);
        Assert.Equal(
            [("Có cần tài khoản không?", "Có, bằng số điện thoại", (string?)"Đặt lịch"), ("Huỷ trước bao lâu?", "1 ngày", null)],
            input.AnsweredQuestions!.Select(a => (a.Question, a.Answer, a.FeatureName)));
        Assert.Contains("\"answered_questions\"", _lastRequest.UserPrompt);
        Assert.Equal(["a1", "a2"], input.AnsweredQuestions!.Select(a => a.Id));
    }

    [Fact]
    public async Task WithoutAnsweredQuestions_ThePromptHasNoSuchPart()
    {
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(TestData.Definition(), analyzedBefore: false), new AnalyzeProductDefinitionRequest { AnsweredQuestions = [] });

        Assert.DoesNotContain("answered_questions", _lastRequest!.UserPrompt);
    }

    [Fact]
    public async Task TheResponse_CarriesTheCleanedQuestions_WhichAreStoredForTheNextRead()
    {
        var output = Output(Item("n1", "Đặt lịch"));
        output.ClarifyingQuestions =
        [
            new DefineClarifyingQuestionOutput { Id = "q1", Question = "Đặt trước tối đa bao lâu?", FeatureName = "Đặt lịch", SuggestedAnswers = ["7 ngày", "30 ngày"] },
            new DefineClarifyingQuestionOutput { Id = "q2", Question = "Có cần tài khoản không?", FeatureName = "", SuggestedAnswers = ["Có", "Không"] },
            new DefineClarifyingQuestionOutput { Id = "q3", Question = "Có cần tài khoản không?", FeatureName = "", SuggestedAnswers = [] }
        ];
        AiAnswers(output);

        var definition = TestData.Definition();
        var repository = Repository(definition, analyzedBefore: true);
        var response = await Analyze(repository, new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Có cần tài khoản không?", Answer = "Có" }]
        });

        // What GET reads back: the answered question stays out, and a later failed run does not replace it.
        AiAnswersJson("{ not json");
        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Analyze(repository));
        var stored = DefineClarifyingQuestionRules.Read(await repository.GetLatestSuccessfulRawResponseAsync(definition.Id));
        Assert.Equal("q1", Assert.Single(stored).Id);

        var question = Assert.Single(response.ClarifyingQuestions);
        Assert.Equal("q1", question.Id);
        Assert.Equal("Đặt lịch", question.FeatureName);
        Assert.Equal(["7 ngày", "30 ngày"], question.SuggestedAnswers);
    }

    [Fact]
    public async Task AQuestionAboutTheWholeProduct_HasNoFeatureName()
    {
        var output = Output(Item("n1", "Đặt lịch"));
        output.ClarifyingQuestions = [new DefineClarifyingQuestionOutput { Id = "q1", Question = "Có cần tài khoản không?", FeatureName = "" }];
        AiAnswers(output);

        var response = await Analyze(Repository(TestData.Definition(), analyzedBefore: false));

        Assert.Null(Assert.Single(response.ClarifyingQuestions).FeatureName);
    }

    [Fact]
    public async Task TheSchema_AsksForCriteria_OneOfTwoKindsOfEdgeCase_AndQuestions()
    {
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(TestData.Definition(), analyzedBefore: false));

        var schema = JsonDocument.Parse(_lastRequest!.JsonSchema).RootElement;
        var feature = schema.GetProperty("properties").GetProperty("features").GetProperty("items");
        var required = feature.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("acceptance_criteria", required);
        Assert.Contains("edge_cases", required);
        Assert.Contains("data_sources", required);
        var kinds = feature.GetProperty("properties").GetProperty("edge_cases").GetProperty("items")
            .GetProperty("properties").GetProperty("kind").GetProperty("enum").EnumerateArray().Select(e => e.GetString());
        Assert.Equal(["empty_result", "unavailable"], kinds);
        Assert.Contains("clarifying_questions", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Contains("answer_uses", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    // ---------- Asking before the first analysis ----------

    private const string AskedJson = """
        { "primary_persona": "Người thuê", "sketch": [ { "feature_name": "Đặt cọc" } ],
          "clarifying_questions": [ { "id": "q1", "topic": "access", "visible_difference": "x",
            "question": "Ai xem được số điện thoại?", "feature_name": "Đặt cọc", "suggested_answers": ["Chủ nhà"] } ] }
        """;

    [Fact]
    public async Task AskingQuestions_StoresNothing_SoTheNextRunIsStillTheFirst()
    {
        var definition = TestData.Definition();
        var repository = Repository(definition, analyzedBefore: false);
        AiAnswersJson(AskedJson);

        var response = await Service(repository).AskQuestionsAsync(_userId, _workspaceId, null);

        Assert.Equal("Ai xem được số điện thoại?", Assert.Single(response.ClarifyingQuestions).Question);
        Assert.Empty(repository.Runs);
        Assert.Equal(0, repository.Saves);
        Assert.Empty(definition.Features);
        Assert.Equal(AiCallPurpose.DefineAnalysis, _lastRequest!.Purpose);
        Assert.Contains("same_thing_twice", _lastRequest.JsonSchema);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "clarifying_questions": null }""")]
    [InlineData("""{ "clarifying_questions": [ { "id": "q1", "question": "A?", "feature_name": "", "suggested_answers": null } ] }""")]
    public async Task UnreadableQuestions_AreAnError_NotAnEmptyList(string json)
    {
        AiAnswersJson(json);

        await Assert.ThrowsAsync<AiOutputInvalidException>(() =>
            Service(Repository(TestData.Definition(), analyzedBefore: false)).AskQuestionsAsync(_userId, _workspaceId, null));
    }

    [Fact]
    public async Task SkippedQuestions_ReachTheAi()
    {
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(TestData.Definition(), analyzedBefore: false),
            new AnalyzeProductDefinitionRequest { SkippedQuestions = ["Hủy cọc thì sao?"] });

        var input = JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;
        Assert.Equal(["Hủy cọc thì sao?"], input.SkippedQuestions);
    }

    // ---------- Answers kept for a re-analysis ----------

    private static AnsweredQuestionDto Answered(string question, string answer) => new() { Question = question, Answer = answer };

    private static AnsweredQuestion Kept(string question, string? answer, string? featureName = null) =>
        new() { Question = question, Answer = answer, FeatureName = featureName, AnsweredAt = DateTime.UtcNow.AddDays(-1) };

    private DefineAnalysisInput SentInput() => JsonSerializer.Deserialize<DefineAnalysisInput>(_lastRequest!.UserPrompt, AiJson.Options)!;

    [Fact]
    public async Task AnswersAndSkips_AreStored_WhenTheAnalysisSucceeds()
    {
        var definition = TestData.Definition();
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: false), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [Answered("Cần tài khoản?", "Có")],
            SkippedQuestions = [" Hủy cọc? ", "cần tài khoản?"]
        });

        Assert.Equal([("Cần tài khoản?", (string?)"Có"), ("Hủy cọc?", null)],
            definition.AnsweredQuestions.Select(a => (a.Question, a.Answer)));
    }

    [Fact]
    public async Task AFailedAnalysis_StoresNoAnswers()
    {
        var definition = TestData.Definition();
        AiAnswersJson("{ not json");

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => Analyze(Repository(definition, analyzedBefore: false),
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered("A?", "Có")] }));

        Assert.Empty(definition.AnsweredQuestions);
    }

    [Fact]
    public async Task AnEarlierAnswer_IsContextOnly_NeverRewritingCriteriaOrReportedUnapplied()
    {
        var kept = Stored("Đặt lịch", decided: true);
        var undecided = Stored("Hủy lịch");
        undecided.Origin = FeatureOrigin.FromCommittedList;
        var definition = TestData.Definition(kept, undecided);
        definition.AnsweredQuestions = [Kept("Cần tài khoản?", "Có", "Hủy lịch"), Kept("Hủy cọc?", null)];
        var item = Returned(undecided, "When tôi làm, tôi thấy mới.");
        item.Origin = FeatureOrigin.FromCommittedList;
        AiAnswers(Output(Returned(kept, kept.AcceptanceCriteria!), item));

        var response = await Analyze(Repository(definition, analyzedBefore: true));

        var input = SentInput();
        Assert.Null(input.AnsweredQuestions);
        var earlier = Assert.Single(input.EarlierAnswers!);
        Assert.Equal(("Cần tài khoản?", "Có", (string?)"Hủy lịch"), (earlier.Question, earlier.Answer, earlier.FeatureName));
        Assert.Equal(["Hủy cọc?"], input.SkippedQuestions);
        Assert.Equal("- When tôi làm, tôi thấy cũ.", undecided.AcceptanceCriteria);
        Assert.Empty(response.UnappliedAnswers);
    }

    [Fact]
    public async Task AnsweringAgain_ReplacesTheStoredEntry_AndOnlyTheNewAnswerIsSent()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = [Kept("Cần tài khoản?", "Có"), Kept("Hủy cọc?", null)];
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: true), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [Answered("cần tài khoản?", "Không"), Answered("Hủy cọc?", "Mất cọc")]
        });

        var input = SentInput();
        Assert.Null(input.EarlierAnswers);
        Assert.Null(input.SkippedQuestions);
        Assert.Equal([("cần tài khoản?", (string?)"Không"), ("Hủy cọc?", "Mất cọc")],
            definition.AnsweredQuestions.Select(a => (a.Question, a.Answer)));
    }

    [Fact]
    public async Task ASkip_NeverErasesAStoredAnswer()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = [Kept("Cần tài khoản?", "Có")];
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: true),
            new AnalyzeProductDefinitionRequest { SkippedQuestions = ["Cần tài khoản?"] });

        Assert.Null(SentInput().SkippedQuestions);
        Assert.Equal("Có", Assert.Single(definition.AnsweredQuestions).Answer);
    }

    [Fact]
    public async Task AnEarlierAnsweredQuestion_IsNotAskedAgain_AStoredSkipStaysOpen()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = [Kept("Cần tài khoản?", "Có"), Kept("Hủy cọc?", null)];
        var output = Output(Item("n1", "Đặt lịch"));
        output.ClarifyingQuestions =
        [
            new DefineClarifyingQuestionOutput { Id = "q1", Question = "Hủy cọc?", FeatureName = "" },
            new DefineClarifyingQuestionOutput { Id = "q2", Question = "Cần tài khoản?", FeatureName = "" }
        ];
        AiAnswers(output);

        var response = await Analyze(Repository(definition, analyzedBefore: true));

        Assert.Equal("Hủy cọc?", Assert.Single(response.ClarifyingQuestions).Question);
    }

    [Fact]
    public async Task OnlyTheNewestStoredQuestions_AreKept()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = Enumerable.Range(1, 20).Select(i => Kept($"Q{i}?", "Có")).ToList();
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: true),
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered("Mới?", "Có")] });

        Assert.Equal(20, definition.AnsweredQuestions.Count);
        Assert.Equal("Q2?", definition.AnsweredQuestions[0].Question);
        Assert.Equal("Mới?", definition.AnsweredQuestions[^1].Question);
    }

    [Fact]
    public async Task ASkip_NeverPushesOutAStoredAnswer()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = Enumerable.Range(1, 20).Select(i => Kept($"Q{i}?", "Có")).ToList();
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: true),
            new AnalyzeProductDefinitionRequest { SkippedQuestions = ["Mới?"] });

        Assert.Equal(20, definition.AnsweredQuestions.Count);
        Assert.All(definition.AnsweredQuestions, a => Assert.Equal("Có", a.Answer));
    }

    [Fact]
    public async Task OverTheLimit_AStoredSkipGoesBeforeAnOlderAnswer()
    {
        var definition = TestData.Definition();
        definition.AnsweredQuestions = Enumerable.Range(1, 19).Select(i => Kept($"Q{i}?", "Có")).Append(Kept("Bỏ?", null)).ToList();
        AiAnswers(Output(Item("n1", "Đặt lịch")));

        await Analyze(Repository(definition, analyzedBefore: true),
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered("Mới?", "Có")] });

        Assert.Equal("Q1?", definition.AnsweredQuestions[0].Question);
        Assert.DoesNotContain(definition.AnsweredQuestions, a => a.Question == "Bỏ?");
    }

    // ---------- What became of the answers ----------

    private static Feature Stored(string name, bool decided = false, string? criteria = "- When tôi làm, tôi thấy cũ.",
        FeatureStatus status = FeatureStatus.Included)
    {
        var feature = TestData.Feature(name, FeatureOrigin.FromCustomerMentioned, status, criteria: criteria);
        feature.DevDecided = decided;
        return feature;
    }

    private static DefineFeatureOutput Returned(Feature feature, string criteria)
    {
        var item = Item(Id(feature), feature.Name, FeatureOrigin.FromCustomerMentioned);
        item.AcceptanceCriteria = criteria;
        return item;
    }

    // One answer about the whole product, and the features the AI says it reached.
    private Task<AnalyzeProductDefinitionResponse> AnswerAboutTheProduct(
        Feature[] features, DefineFeatureOutput[] returned, params string[] claimed)
    {
        var output = Output(returned);
        output.AnswerUses = [new DefineAnswerUseOutput { AnswerId = "a1", FeatureIds = claimed.ToList() }];
        AiAnswers(output);
        return Analyze(Repository(TestData.Definition(features), analyzedBefore: true), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Cần tài khoản?", Answer = "Có" }]
        });
    }

    [Fact]
    public async Task OnTheFirstRun_AFeatureAnAnswerCallsFor_IsKeptWithItsLinks_AndTheAnswerCountsAsUsed()
    {
        var post = Item("n1", "Đăng tin");
        var approve = Item("n2", "Duyệt tin", role: FeatureRole.Supporting, dependsOn: ["n1"]);
        var view = Item("n3", "Xem danh sách", dependsOn: ["n2"]);
        approve.AcceptanceCriteria = "When tôi duyệt tin, tin được hiện.";
        var output = Output(post, approve, view);
        output.AnswerUses = [new DefineAnswerUseOutput { AnswerId = "a1", FeatureIds = ["n2"] }];
        AiAnswers(output);
        var definition = TestData.Definition();

        var response = await Analyze(Repository(definition, analyzedBefore: false), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Tin cần duyệt không?", Answer = "Có" }]
        });

        Assert.Equal(["Duyệt tin", "Xem danh sách", "Đăng tin"], definition.Features.Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.All(definition.Features, x => Assert.Equal(FeatureStatus.Included, x.Status));
        Assert.Empty(response.UnappliedAnswers);
    }

    [Fact]
    public async Task TwoFeaturesLinkedBothWays_KeepOnlyTheOneWhereTheSupportingRoleActsAfter()
    {
        AiAnswers(Output(
            Item("n1", "Đặt lịch", dependsOn: ["n2"]),
            Item("n2", "Xác nhận lịch", role: FeatureRole.Supporting, dependsOn: ["n1"])));
        var definition = TestData.Definition();
        var repository = Repository(definition, analyzedBefore: false);

        await Analyze(repository);

        var byName = definition.Features.ToDictionary(x => x.Name);
        Assert.Empty(byName["Đặt lịch"].Dependencies);
        Assert.Equal(byName["Đặt lịch"].Id, Assert.Single(byName["Xác nhận lịch"].Dependencies).DependsOnFeatureId);
    }

    // A creating feature the AI linked only through data_sources used to be cut as unused.
    [Fact]
    public async Task ASupportingFeatureNamedAsADataCreator_IsIncludedAndLinked()
    {
        var view = Item("n1", "Xem thực đơn");
        view.DataSources = [new DefineDataSourceOutput { Data = "thực đơn", FeatureId = "n2" }];
        AiAnswers(Output(view, Item("n2", "Quản lý thực đơn", role: FeatureRole.Supporting)));
        var definition = TestData.Definition();

        await Analyze(Repository(definition, analyzedBefore: false));

        var byName = definition.Features.ToDictionary(x => x.Name);
        Assert.Equal(FeatureStatus.Included, byName["Quản lý thực đơn"].Status);
        Assert.Equal(byName["Quản lý thực đơn"].Id, Assert.Single(byName["Xem thực đơn"].Dependencies).DependsOnFeatureId);
    }

    [Fact]
    public async Task ACycleBetweenKeptFeatures_DoesNotStopTheAiCycleBeingCut()
    {
        var a = TestData.Feature("Đặt lịch", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        var b = TestData.Feature("Lịch bác sĩ", FeatureOrigin.FromCustomerMentioned, FeatureStatus.Included);
        TestData.DependsOn(a, b);
        TestData.DependsOn(b, a);
        var repository = Repository(TestData.Definition(a, b), analyzedBefore: true);
        AiAnswers(Output(
            Item(Id(a), "Đặt lịch", FeatureOrigin.FromCustomerMentioned),
            Item(Id(b), "Lịch bác sĩ", FeatureOrigin.FromCustomerMentioned),
            Item("n1", "Gửi nhắc lịch", dependsOn: ["n2"]),
            Item("n2", "Chọn giờ nhắc", dependsOn: ["n1"])));

        await Analyze(repository);

        Assert.Single(repository.AddedDependencies);
        Assert.Single(a.Dependencies);
        Assert.Single(b.Dependencies);
        Assert.Empty(repository.RemovedDependencies);
    }

    [Fact]
    public async Task AnAnswerAboutTheProduct_RewritesOnlyTheFeaturesTheAiNames()
    {
        var named = Stored("Đặt lịch");
        var other = Stored("Xem giờ");

        var response = await AnswerAboutTheProduct([named, other],
            [Returned(named, "When tôi đăng nhập, tôi thấy mới."), Returned(other, "When tôi xem, tôi thấy khác.")], Id(named));

        Assert.Equal("- Khi tôi đăng nhập, tôi thấy mới.", named.AcceptanceCriteria);
        Assert.Equal("- When tôi làm, tôi thấy cũ.", other.AcceptanceCriteria);
        Assert.Empty(response.UnappliedAnswers);
    }

    [Fact]
    public async Task AnAnswerHeldBackByADecidedFeature_IsReported_EvenWhenItReachedAnother()
    {
        var open = Stored("Đặt lịch");
        var decided = Stored("Xem giờ", decided: true);

        var response = await AnswerAboutTheProduct([open, decided],
            [Returned(open, "When tôi đăng nhập, tôi thấy mới."), Returned(decided, "When tôi đăng nhập, tôi thấy giờ.")],
            Id(open), Id(decided));

        Assert.Equal("- When tôi làm, tôi thấy cũ.", decided.AcceptanceCriteria);
        var unapplied = Assert.Single(response.UnappliedAnswers);
        Assert.Equal("Có", unapplied.Answer);
        Assert.Equal(decided.Id, Assert.Single(unapplied.KeptFeatures).Id);
    }

    // The cleaning turns "When" into "Khi" and adds "- ": that is not a change the developer missed out on.
    [Theory]
    [InlineData("- When tôi làm, tôi thấy cũ.")]
    [InlineData("When tôi làm, tôi thấy cũ.")]
    public async Task ADecidedFeatureThatAlreadySaysIt_IsNotReported(string stored)
    {
        var decided = Stored("Đặt lịch", decided: true, criteria: stored);

        var response = await AnswerAboutTheProduct([decided], [Returned(decided, "Khi tôi làm, tôi thấy cũ.")], Id(decided));

        Assert.Empty(response.UnappliedAnswers);
    }

    [Fact]
    public async Task ADecidedFeatureWithoutCriteria_IsFilled_AndNotReported()
    {
        var decided = Stored("Đặt lịch", decided: true, criteria: null);

        var response = await AnswerAboutTheProduct([decided], [Returned(decided, "When tôi làm, tôi thấy mới.")], Id(decided));

        Assert.NotNull(decided.AcceptanceCriteria);
        Assert.Empty(response.UnappliedAnswers);
    }

    [Theory]
    [InlineData(false, "When tôi làm, tôi thấy mới.", false)]
    [InlineData(false, "", true)]
    public async Task AnAnswerNoCriteriaShow_IsReportedWithoutKeptFeatures(bool decided, string fromAi, bool claimIt)
    {
        var feature = Stored("Đặt lịch", decided);

        var response = await AnswerAboutTheProduct([feature], [Returned(feature, fromAi)], claimIt ? Id(feature) : "unknown");

        Assert.Empty(Assert.Single(response.UnappliedAnswers).KeptFeatures);
        Assert.Equal("- When tôi làm, tôi thấy cũ.", feature.AcceptanceCriteria);
    }

    [Fact]
    public async Task AnAnswerThatDroppedTheAisOwnProposal_IsNotReported()
    {
        var proposal = TestData.Feature("Đăng nhập", FeatureOrigin.FromAi);

        var response = await AnswerAboutTheProduct([proposal], [Item("n1", "Đặt lịch")], Id(proposal));

        Assert.Empty(response.UnappliedAnswers);
    }

    [Fact]
    public async Task EachAnswer_IsReportedOnItsOwn()
    {
        var output = Output(Item("n1", "Đặt lịch"));
        output.Features[0].AcceptanceCriteria = "When tôi đặt, tôi thấy mã.";
        output.AnswerUses = [new DefineAnswerUseOutput { AnswerId = "a2", FeatureIds = ["n1"] }];
        AiAnswers(output);

        var response = await Analyze(Repository(TestData.Definition(), analyzedBefore: false), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions =
            [
                new AnsweredQuestionDto { Question = "Một?", Answer = "Có" },
                new AnsweredQuestionDto { Question = "Hai?", Answer = "Không" }
            ]
        });

        Assert.Equal("Một?", Assert.Single(response.UnappliedAnswers).Question);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task ADecidedNameMatch_HoldsTheAnswerBack_OnlyWhenTheAiNamedNoOtherFeature(bool claimsOther, int unapplied)
    {
        var decided = Stored("Đặt lịch", decided: true);
        var other = Stored("Xem giờ");
        var output = Output(Returned(decided, "When tôi làm, tôi thấy mới."), Returned(other, "When tôi xem, tôi thấy mới."));
        output.AnswerUses = [new DefineAnswerUseOutput { AnswerId = "a1", FeatureIds = claimsOther ? [Id(other)] : [] }];
        AiAnswers(output);

        var response = await Analyze(Repository(TestData.Definition(decided, other), analyzedBefore: true), new AnalyzeProductDefinitionRequest
        {
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Cần gì?", Answer = "Tên", FeatureName = "Đặt lịch" }]
        });

        Assert.Equal(unapplied, response.UnappliedAnswers.Count);
    }

    [Fact]
    public async Task AnExcludedDecidedFeature_IsNotListedAsKept()
    {
        var excluded = Stored("Đặt lịch", decided: true, status: FeatureStatus.Excluded);

        var response = await AnswerAboutTheProduct([excluded], [Returned(excluded, "When tôi làm, tôi thấy mới.")], Id(excluded));

        Assert.Empty(Assert.Single(response.UnappliedAnswers).KeptFeatures);
    }
}
