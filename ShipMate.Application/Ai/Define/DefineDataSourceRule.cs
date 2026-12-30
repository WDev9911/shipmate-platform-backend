namespace ShipMate.Application.Ai.Define;

/// <summary>
/// The AI often forgets that a feature showing records needs the one creating them. It is asked to name that feature
/// for every feature (data_sources), and the link is added here.
/// </summary>
public static class DefineDataSourceRule
{
    /// <returns>The sources naming a feature that does not exist, for the log.</returns>
    public static IReadOnlyList<string> Link(DefineAnalysisOutput output, IReadOnlyCollection<string> keptFeatureIds)
    {
        var known = new HashSet<string>(output.Features.Select(f => f.Id).Concat(keptFeatureIds),
            StringComparer.OrdinalIgnoreCase);
        var unknown = new List<string>();
        var links = new List<(DefineFeatureOutput Consumer, string CreatorId, string Data)>();

        foreach (var feature in output.Features)
        {
            foreach (var source in (feature.DataSources ?? []).OfType<DefineDataSourceOutput>())
            {
                if (string.IsNullOrWhiteSpace(source.FeatureId) || Same(source.FeatureId, feature.Id))
                {
                    continue;
                }

                if (!known.Contains(source.FeatureId))
                {
                    unknown.Add($"{feature.Id} -> {source.FeatureId}");
                    continue;
                }

                // The spelling the rest of the run looks features up by. A kept feature may be left out of the output.
                var creatorId = output.Features.FirstOrDefault(f => Same(f.Id, source.FeatureId))?.Id
                    ?? keptFeatureIds.First(id => Same(id, source.FeatureId));
                links.Add((feature, creatorId, source.Data ?? string.Empty));
            }
        }

        // shortcut: only a direct reverse depends_on is dropped; in a longer cycle a data link may still be cut.
        foreach (var (consumer, creatorId, _) in links)
        {
            var creator = output.Features.FirstOrDefault(f => f.Id == creatorId);
            if (creator is not null && !links.Any(l => l.Consumer == creator && Same(l.CreatorId, consumer.Id)))
            {
                creator.DependsOn.RemoveAll(d => Same(d.FeatureId, consumer.Id));
            }
        }

        foreach (var (consumer, creatorId, data) in links)
        {
            if (!consumer.DependsOn.Any(d => Same(d.FeatureId, creatorId)))
            {
                consumer.DependsOn.Add(new DefineDependencyOutput { FeatureId = creatorId, Reason = data });
            }
        }

        return unknown;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
