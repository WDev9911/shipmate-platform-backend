using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Define;

/// <summary>
/// The AI names the two halves of a piece of work in <c>other_side</c> but sometimes forgets the depends_on between
/// them, so the link "frontend depends on backend" is added here, before the result is checked and saved.
/// </summary>
public static class DefineSideLinks
{
    public static void Add(DefineAnalysisOutput output)
    {
        // The validator rejects repeated ids later; here the first one wins.
        var byId = new Dictionary<string, DefineFeatureOutput>(StringComparer.OrdinalIgnoreCase);
        foreach (var feature in output.Features)
        {
            byId.TryAdd(feature.Id, feature);
        }

        foreach (var feature in output.Features)
        {
            if (string.IsNullOrWhiteSpace(feature.OtherSide)
                || !byId.TryGetValue(feature.OtherSide, out var other)
                || other.Layer == feature.Layer
                || other.AiAssessment.Verdict != feature.AiAssessment.Verdict)
            {
                continue;
            }

            var (frontend, backend) = feature.Layer == FeatureLayer.Frontend ? (feature, other) : (other, feature);

            // Already linked, or the backend one already waits for the frontend one and the link would make a cycle.
            if (Reaches(frontend, backend.Id, byId) || Reaches(backend, frontend.Id, byId))
            {
                continue;
            }

            frontend.DependsOn.Add(new DefineDependencyOutput { FeatureId = backend.Id });
        }
    }

    private static bool Reaches(
        DefineFeatureOutput from, string targetId, IReadOnlyDictionary<string, DefineFeatureOutput> byId)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DefineFeatureOutput>([from]);
        while (pending.TryPop(out var current))
        {
            foreach (var dependency in current.DependsOn)
            {
                if (string.Equals(dependency.FeatureId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (seen.Add(dependency.FeatureId) && byId.TryGetValue(dependency.FeatureId, out var next))
                {
                    pending.Push(next);
                }
            }
        }

        return false;
    }
}
