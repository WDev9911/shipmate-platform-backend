using System.Text.Json;
using System.Text.Json.Serialization;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.DTOs.ProductDefinitions;

/// <summary>The content of a feature at one point in time, stored as JSON in change_history (DEFINE step 8).</summary>
public record FeatureContentSnapshot(
    string Name,
    string Description,
    string? Scope,
    FeatureOrigin Origin,
    IReadOnlyList<FeatureOrigin> Sources,
    FeatureStatus Status,
    FeatureLayer? Layer = null,
    string? AcceptanceCriteria = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    public static FeatureContentSnapshot Of(Feature feature) =>
        new(feature.Name, feature.Description, feature.Scope, feature.Origin, feature.Sources.ToList(), feature.Status,
            feature.Layer, feature.AcceptanceCriteria);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static string ToJson(IEnumerable<FeatureContentSnapshot> snapshots) =>
        JsonSerializer.Serialize(snapshots, JsonOptions);

    public static FeatureContentSnapshot? Parse(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<FeatureContentSnapshot>(json, JsonOptions);

    // A merge stores the "before" of both features as an array; every other change stores a single snapshot.
    public static IReadOnlyList<FeatureContentSnapshot> ParseMany(string? json)
    {
        if (json is null)
        {
            return [];
        }

        return json.TrimStart().StartsWith('[')
            ? JsonSerializer.Deserialize<List<FeatureContentSnapshot>>(json, JsonOptions) ?? []
            : [JsonSerializer.Deserialize<FeatureContentSnapshot>(json, JsonOptions)!];
    }
}
