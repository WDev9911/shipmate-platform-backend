using System.Text.Json;
using System.Text.Json.Serialization;
using ShipMate.Application.Ai.Define;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Application.Ai.Lock;

public class ChallengeDraftInput
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Problem { get; set; }
    public string? Solution { get; set; }
    public string? PrimaryPersona { get; set; }
    public ProjectConstraints? Constraints { get; set; }
    public List<PersonaConflictFeatureInput> Features { get; set; } = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DefineAnsweredQuestionInput>? AnsweredQuestions { get; set; }
}

public class ChallengeDraftOutput
{
    public List<DefineClarifyingQuestionOutput> ClarifyingQuestions { get; set; } = new();
    public string Description { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;
    public string? AcceptanceCriteria { get; set; }
}

/// <summary>Writes up a Feature Challenge from a few words, with at most one round of questions. Saves nothing.</summary>
public static class ChallengeDraftClient
{
    public const int MaxQuestions = 3;

    private static readonly Lazy<string> SystemInstruction =
        new(() => AiResources.ReadText(LockPrompts.ChallengeDraftSystemInstructionFile));

    private static readonly Lazy<string> OutputSchema =
        new(() => AiResources.ReadText(LockPrompts.ChallengeDraftSchemaFile));

    public static async Task<ChallengeDraftOutput> DraftAsync(
        IAiGateway aiGateway, ChallengeDraftInput input, CancellationToken cancellationToken)
    {
        var response = await aiGateway.GenerateJsonAsync(new AiJsonRequest
        {
            Purpose = AiCallPurpose.ChallengeDraft,
            SystemInstruction = SystemInstruction.Value,
            UserPrompt = JsonSerializer.Serialize(input, AiJson.PromptOptions),
            JsonSchema = OutputSchema.Value
        }, cancellationToken);

        ChallengeDraftOutput? output;
        try
        {
            output = JsonSerializer.Deserialize<ChallengeDraftOutput>(response.Json, AiJson.Options);
        }
        catch (JsonException)
        {
            throw new AiOutputInvalidException(response.Json);
        }

        if (output?.ClarifyingQuestions is null || string.IsNullOrWhiteSpace(output.Description)
            || string.IsNullOrWhiteSpace(output.Scope) || output.ClarifyingQuestions.Any(q =>
                q?.Id is null || q.Question is null || q.FeatureName is null || q.SuggestedAnswers is null))
        {
            throw new AiOutputInvalidException(response.Json);
        }

        Clean(output, input);
        return output;
    }

    // The same cleaning DEFINE does, on a list of one feature.
    private static void Clean(ChallengeDraftOutput output, ChallengeDraftInput input)
    {
        var typed = $"{input.Name}\n{input.Description}";
        var item = new DefineFeatureOutput
        {
            Name = input.Name,
            Description = output.Description,
            AcceptanceCriteria = output.AcceptanceCriteria ?? string.Empty
        };
        var wrapper = new DefineAnalysisOutput { Features = [item], ClarifyingQuestions = output.ClarifyingQuestions };

        DefineAcceptanceCriteriaRules.Apply(wrapper, typed, []);
        DefineClarifyingQuestionRules.DropTechnical(wrapper, typed);
        DefineClarifyingQuestionRules.Clean(wrapper, input.AnsweredQuestions?.Select(a => a.Question) ?? []);

        output.AcceptanceCriteria = Feature.NormalizeAcceptanceCriteria(item.AcceptanceCriteria);
        output.Description = output.Description.Trim();
        output.Scope = output.Scope.Trim();
        // One round only.
        output.ClarifyingQuestions = input.AnsweredQuestions is null
            ? wrapper.ClarifyingQuestions.Take(MaxQuestions).ToList()
            : [];
    }
}
