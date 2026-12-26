using ShipMate.Domain.Policies;

namespace ShipMate.Tests.Domain;

public class BuildBranchPolicyTests
{
    private static readonly Guid FeatureId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Theory]
    [InlineData("feature/huy-lich-da-dat-76cad992-octocat")]
    [InlineData("feature/11111111-1111-1111-1111-111111111111-octocat")]
    public void FeatureBranch_IsRecognised(string branch) =>
        Assert.Equal(BuildBranchKind.Feature, BuildBranchPolicy.Classify(branch));

    [Theory]
    [InlineData("main")]
    [InlineData("develop")]
    [InlineData("release/1.0")]
    public void SharedBranches_AreProtected(string branch) =>
        Assert.Equal(BuildBranchKind.Protected, BuildBranchPolicy.Classify(branch));

    [Theory]
    [InlineData("hotfix/42-octocat")]
    [InlineData("hotfix/")]
    public void HotfixBranches_AreRecognised(string branch) =>
        Assert.Equal(BuildBranchKind.Hotfix, BuildBranchPolicy.Classify(branch));

    [Theory]
    [InlineData("my-branch")]
    [InlineData("feature/")]
    [InlineData("staging/11111111-1111-1111-1111-111111111111-octocat")]
    [InlineData("")]
    public void AnythingElse_IsInvalid(string branch) =>
        Assert.Equal(BuildBranchKind.Invalid, BuildBranchPolicy.Classify(branch));

    [Fact]
    public void StagingBranch_MirrorsTheFeatureBranch() =>
        Assert.Equal(
            $"staging/{FeatureId}-octocat",
            BuildBranchPolicy.StagingBranchFor($"feature/{FeatureId}-octocat"));

    [Fact]
    public void FeatureBranch_IsFoundFromItsStagingBranch() =>
        Assert.Equal(
            $"feature/{FeatureId}-octocat",
            BuildBranchPolicy.FeatureBranchFor(BuildBranchPolicy.StagingBranchFor($"feature/{FeatureId}-octocat")));

    [Theory]
    [InlineData("staging/")]
    [InlineData("staging")]
    [InlineData("feature/dat-lich-1a2b3c4d-octocat")]
    [InlineData("main")]
    [InlineData("Staging/dat-lich-1a2b3c4d-octocat")]
    [InlineData("")]
    public void OtherBranches_HaveNoFeatureBranch(string branch) =>
        Assert.Null(BuildBranchPolicy.FeatureBranchFor(branch));
}
