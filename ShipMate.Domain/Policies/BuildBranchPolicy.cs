namespace ShipMate.Domain.Policies;

public enum BuildBranchKind
{
    // feature/...: which feature it is comes from the branch ShipMate registered, not from the name
    Feature,
    // main, develop, release/*: shared branches, never submitted from
    Protected,
    Hotfix,
    // Anything else
    Invalid
}

/// <summary>BUILD: what a submitted branch name means.</summary>
public static class BuildBranchPolicy
{
    private const string FeaturePrefix = "feature/";
    private const string StagingPrefix = "staging/";

    public static BuildBranchKind Classify(string branchName)
    {
        if (branchName is "main" or "develop" || branchName.StartsWith("release/", StringComparison.Ordinal))
        {
            return BuildBranchKind.Protected;
        }

        if (branchName.StartsWith("hotfix/", StringComparison.Ordinal))
        {
            return BuildBranchKind.Hotfix;
        }

        return branchName.StartsWith(FeaturePrefix, StringComparison.Ordinal) && branchName.Length > FeaturePrefix.Length
            ? BuildBranchKind.Feature
            : BuildBranchKind.Invalid;
    }

    // The developer pushes to staging/{same name as the feature branch}; ShipMate later moves it to feature/...
    public static string StagingBranchFor(string featureBranch) =>
        StagingPrefix + featureBranch[FeaturePrefix.Length..];

    // The other way round, for a push GitHub reports: null when the branch is not a staging branch.
    public static string? FeatureBranchFor(string stagingBranch) =>
        stagingBranch.StartsWith(StagingPrefix, StringComparison.Ordinal) && stagingBranch.Length > StagingPrefix.Length
            ? FeaturePrefix + stagingBranch[StagingPrefix.Length..]
            : null;
}
