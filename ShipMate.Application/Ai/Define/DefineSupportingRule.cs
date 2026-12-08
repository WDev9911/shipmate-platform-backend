using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Define;

/// <summary>
/// Spec step 2.2: a supporting feature is only worth proposing for the primary persona's journey, so it must be linked
/// to a primary feature of the MVP, directly or through other supporting ones. Either direction counts: "approve the
/// request" naturally depends on the request being made. The AI forgets such a link often enough that rejecting the
/// whole analysis is too costly, so an unlinked one is proposed for cutting and the developer decides.
/// </summary>
public static class DefineSupportingRule
{
    public const string CutReason =
        "Chưa có tính năng chính nào nối với tính năng phụ trợ này nên tạm đề xuất loại. Hãy giữ lại nếu sản phẩm cần nó.";

    /// <param name="keptFeatureIds">Features the AI may not regenerate: the developer's call, so never cut here.</param>
    /// <returns>The ids that were cut.</returns>
    public static IReadOnlyList<string> CutUnlinked(DefineAnalysisOutput output, IReadOnlyCollection<string> keptFeatureIds)
    {
        var keptIds = new HashSet<string>(keptFeatureIds, StringComparer.OrdinalIgnoreCase);
        var linked = LinkedToAPrimaryFeature(output.Features, keptIds);

        var unlinked = output.Features
            .Where(f => f.Role == FeatureRole.Supporting
                        && f.AiAssessment.Verdict != AiVerdict.NotRequired
                        && !linked.Contains(f.Id))
            .ToList();

        foreach (var feature in unlinked)
        {
            feature.AiAssessment.Verdict = AiVerdict.NotRequired;
            feature.AiAssessment.Reason = $"{CutReason} Lý do AI đưa ra: {feature.AiAssessment.Reason}";
        }

        return unlinked.Select(f => f.Id).ToList();
    }

    // Ids of the primary and kept features, and of everything connected to them by depends_on. A feature the AI cut
    // is not in the MVP, so no link through it counts; kept features are the developer's call, whatever the AI says.
    private static HashSet<string> LinkedToAPrimaryFeature(
        IReadOnlyCollection<DefineFeatureOutput> features, HashSet<string> keptIds)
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
