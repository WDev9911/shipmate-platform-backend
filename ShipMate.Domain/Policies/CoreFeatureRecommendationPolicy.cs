using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Domain.Policies;

/// <summary>
/// DEFINE soft recommendation: an effective MVP usually has 3-5 core features. Only primary features that
/// are not excluded count; supporting features are reported separately. Never a hard limit.
/// What is counted is jobs, not features. DEFINE now makes one feature per job, with no side, and each counts once;
/// an older job that was split into a backend and a frontend feature still counts once, not twice.
/// </summary>
public static class CoreFeatureRecommendationPolicy
{
    public const int RecommendedMin = 3;
    public const int RecommendedMax = 5;

    public static int CountCoreFeatures(IEnumerable<Feature> features) => CountJobs(features, FeatureRole.Primary);

    public static int CountSupportingFeatures(IEnumerable<Feature> features) =>
        CountJobs(features, FeatureRole.Supporting);

    // A backend feature that a frontend one of the same role depends on is already counted through that screen.
    private static int CountJobs(IEnumerable<Feature> features, FeatureRole role)
    {
        var counted = features.Where(f => f.Role == role && f.Status != FeatureStatus.Excluded).ToList();
        var usedByFrontend = counted
            .Where(f => f.Layer == FeatureLayer.Frontend)
            .SelectMany(f => f.Dependencies)
            .Select(d => d.DependsOnFeatureId)
            .ToHashSet();

        return counted.Count(f => f.Layer != FeatureLayer.Backend || !usedByFrontend.Contains(f.Id));
    }

    public static bool ExceedsRecommendation(int coreFeatureCount) => coreFeatureCount > RecommendedMax;
}
