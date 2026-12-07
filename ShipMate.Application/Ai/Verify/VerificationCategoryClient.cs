using System.Text.Json;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Verify;

/// <summary>Asks the AI which of the five checks each feature belongs under.</summary>
public static class VerificationCategoryClient
{
    public const string SystemInstructionFile = "verify-category.system.md";
    public const string SchemaFile = "verify-category.schema.json";

    private static readonly Lazy<string> SystemInstruction = new(() => AiResources.ReadText(SystemInstructionFile));
    private static readonly Lazy<string> OutputSchema = new(() => AiResources.ReadText(SchemaFile));

    // Features go by their number in the list: a model copies a small number reliably, a GUID not always.
    private record Input(IReadOnlyList<InputFeature> Features);

    private record InputFeature(int Ref, string Name, string Description, string? Scope, string? Layer);

    private record Output(List<OutputPlacement>? Placements);

    private record OutputPlacement(int Ref, string? Check, string? Reason);

    /// <summary>A feature the answer leaves out, or puts under a check that doesn't exist, gets no placement.</summary>
    public static async Task<IReadOnlyList<AiPlacement>> SortAsync(
        IAiGateway aiGateway, IReadOnlyList<SnapshotFeature> features, CancellationToken cancellationToken)
    {
        var input = new Input(
            features.Select((f, index) => new InputFeature(
                index + 1, f.Name, f.Description, f.Scope, f.Layer?.ToString().ToLowerInvariant())).ToList());

        var response = await aiGateway.GenerateJsonAsync(new AiJsonRequest
        {
            Purpose = AiCallPurpose.VerifyCategory,
            SystemInstruction = SystemInstruction.Value,
            UserPrompt = JsonSerializer.Serialize(input, AiJson.PromptOptions),
            JsonSchema = OutputSchema.Value
        }, cancellationToken);

        Output? output;
        try
        {
            output = JsonSerializer.Deserialize<Output>(response.Json, AiJson.Options);
        }
        catch (JsonException)
        {
            throw new AiOutputInvalidException(response.Json);
        }

        if (output?.Placements is not { } placements)
        {
            throw new AiOutputInvalidException(response.Json);
        }

        return placements
            .Where(p => p is not null && p.Ref >= 1 && p.Ref <= features.Count
                && p.Check is not null && VerificationItemKeys.IsKnown(p.Check))
            .DistinctBy(p => p.Ref)
            .Select(p => new AiPlacement(features[p.Ref - 1].FeatureId, p.Check!, p.Reason))
            .ToList();
    }
}
