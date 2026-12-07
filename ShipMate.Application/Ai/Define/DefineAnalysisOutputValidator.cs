using ShipMate.Domain.Constants;
using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Define;

/// <summary>
/// Checks the rules a DEFINE analysis must satisfy before anything is saved. The JSON Schema already
/// guarantees the shape; this covers what a schema can't express (ids, references, spec rules).
/// </summary>
public static class DefineAnalysisOutputValidator
{
    /// <param name="committedFeatureIds">Committed features: each must be returned, and only they may use from_committed_list.</param>
    /// <param name="keptFeatureIds">
    /// Every existing feature the AI may not regenerate (committed ones included). They stay even if the AI
    /// leaves them out, so they may still be referenced.
    /// </param>
    public static IReadOnlyList<string> Validate(
        DefineAnalysisOutput output,
        IReadOnlyCollection<string> committedFeatureIds,
        IReadOnlyCollection<string> keptFeatureIds)
    {
        var errors = new List<string>();
        var committedIds = new HashSet<string>(committedFeatureIds, StringComparer.OrdinalIgnoreCase);
        var keptIds = new HashSet<string>(keptFeatureIds, StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(output.Persona.PrimaryPersona))
        {
            errors.Add("The primary persona is empty.");
        }

        var featureIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var feature in output.Features)
        {
            if (string.IsNullOrWhiteSpace(feature.Id) || !featureIds.Add(feature.Id))
            {
                errors.Add($"Feature id '{feature.Id}' is empty or used more than once.");
            }

            if (string.IsNullOrWhiteSpace(feature.Name) || feature.Name.Length > FeatureConstraints.NameMaxLength)
            {
                errors.Add($"Feature '{feature.Id}' has an empty name or one longer than {FeatureConstraints.NameMaxLength} characters.");
            }

            var isCommitted = committedIds.Contains(feature.Id);
            if (isCommitted != (feature.Origin == FeatureOrigin.FromCommittedList))
            {
                errors.Add($"Feature '{feature.Id}' uses origin from_committed_list incorrectly.");
            }
        }

        foreach (var committedId in committedIds.Where(id => !featureIds.Contains(id)))
        {
            errors.Add($"Committed feature '{committedId}' is missing from the output.");
        }

        var referenceableIds = new HashSet<string>(featureIds.Concat(keptIds), StringComparer.OrdinalIgnoreCase);
        foreach (var feature in output.Features)
        {
            foreach (var dependency in feature.DependsOn)
            {
                if (!referenceableIds.Contains(dependency.FeatureId))
                {
                    errors.Add($"Feature '{feature.Id}' depends on unknown feature '{dependency.FeatureId}'.");
                }
                else if (string.Equals(dependency.FeatureId, feature.Id, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Feature '{feature.Id}' depends on itself.");
                }
            }

            var isCommitted = committedIds.Contains(feature.Id);
            if (feature.PossibleDuplicate && !isCommitted
                && (feature.DuplicateOf is null || !committedIds.Contains(feature.DuplicateOf)))
            {
                errors.Add($"Feature '{feature.Id}' is flagged as a possible duplicate but duplicate_of is not a committed feature id.");
            }
        }

        // Spec step 2.2: a supporting feature is only worth proposing for the primary persona's journey, so it must be
        // linked to a primary feature of the MVP, directly or through other supporting ones. Either direction counts:
        // "approve the request" naturally depends on the request being made. Cut features and kept ones (committed ones
        // included) are not checked.
        var linked = LinkedToAPrimaryFeature(output.Features, keptIds);

        foreach (var feature in output.Features.Where(f =>
                     f.Role == FeatureRole.Supporting
                     && f.AiAssessment.Verdict != AiVerdict.NotRequired
                     && !linked.Contains(f.Id)))
        {
            errors.Add($"Supporting feature '{feature.Id}' is not linked to any primary feature in the MVP.");
        }

        return errors;
    }

    // Ids of the primary and kept features, and of everything connected to them by depends_on. A feature the AI cut
    // is not in the MVP, so no link through it counts; kept features are the developer's call, whatever the AI says.
    private static HashSet<string> LinkedToAPrimaryFeature(
        IReadOnlyCollection<DefineFeatureOutput> features, IReadOnlyCollection<string> keptIds)
    {
        var inMvp = new HashSet<string>(
            features.Where(f => f.AiAssessment.Verdict != AiVerdict.NotRequired).Select(f => f.Id).Concat(keptIds),
            StringComparer.OrdinalIgnoreCase);
        var links = features
            .SelectMany(f => f.DependsOn.Select(d => (From: f.Id, To: d.FeatureId)))
            .Where(link => inMvp.Contains(link.From) && inMvp.Contains(link.To))
            .ToList();
        var linked = new HashSet<string>(
            features.Where(f => f.Role == FeatureRole.Primary && inMvp.Contains(f.Id)).Select(f => f.Id).Concat(keptIds),
            StringComparer.OrdinalIgnoreCase);

        bool grew;
        do
        {
            grew = false;
            foreach (var (from, to) in links)
            {
                if (linked.Contains(from) != linked.Contains(to))
                {
                    linked.Add(from);
                    linked.Add(to);
                    grew = true;
                }
            }
        } while (grew);

        return linked;
    }
}
