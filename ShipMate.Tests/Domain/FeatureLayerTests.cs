using System.Security.Cryptography;
using System.Text;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Tests.Domain;

// Every feature is frontend or backend: what the rules do with it.
public class FeatureLayerTests
{
    private static Feature Screen(string name, FeatureRole role = FeatureRole.Primary) =>
        TestData.Feature(name, role: role, layer: FeatureLayer.Frontend);

    private static Feature Api(string name, FeatureRole role = FeatureRole.Primary) =>
        TestData.Feature(name, role: role, layer: FeatureLayer.Backend);

    // ---- counting jobs, not features ----

    [Fact]
    public void AJobBuiltAsAScreenAndItsApi_CountsOnce()
    {
        var (booking, bookingScreen) = (Api("booking"), Screen("booking screen"));
        TestData.DependsOn(bookingScreen, booking);
        var reminder = Api("reminder");
        var aboutPage = Screen("about page");
        var unlabelled = TestData.Feature("typed by hand", layer: null);

        var count = CoreFeatureRecommendationPolicy.CountCoreFeatures(
            [booking, bookingScreen, reminder, aboutPage, unlabelled]);

        Assert.Equal(4, count);
    }

    [Fact]
    public void AnApiWhoseScreenIsExcluded_StillCounts()
    {
        var (booking, bookingScreen) = (Api("booking"), Screen("booking screen"));
        TestData.DependsOn(bookingScreen, booking);
        bookingScreen.Status = FeatureStatus.Excluded;

        Assert.Equal(1, CoreFeatureRecommendationPolicy.CountCoreFeatures([booking, bookingScreen]));
    }

    [Fact]
    public void AnApiUsedByAScreenOfTheOtherRole_CountsUnderItsOwnRole()
    {
        var slots = Api("slots", FeatureRole.Supporting);
        var bookingScreen = Screen("booking screen");
        TestData.DependsOn(bookingScreen, slots);

        Assert.Equal(1, CoreFeatureRecommendationPolicy.CountCoreFeatures([slots, bookingScreen]));
        Assert.Equal(1, CoreFeatureRecommendationPolicy.CountSupportingFeatures([slots, bookingScreen]));
    }

    // ---- ready for Lock ----

    [Fact]
    public void AFeatureWithoutALayer_IsNotReadyForLock()
    {
        var unlabelled = TestData.Feature("a", layer: null);

        var readiness = ProductDefinitionReadinessPolicy.Evaluate(TestData.Definition(unlabelled));

        Assert.False(readiness.IsReady);
        Assert.Equal([unlabelled], readiness.FeaturesWithoutLayer);
    }

    [Fact]
    public void AnExcludedFeatureWithoutALayer_DoesNotBlock()
    {
        var cut = TestData.Feature("cut", status: FeatureStatus.Excluded, layer: null);

        Assert.True(ProductDefinitionReadinessPolicy.Evaluate(TestData.Definition(cut)).IsReady);
    }

    // ---- complexity score ----

    [Fact]
    public void AnotherLayer_DropsTheScore()
    {
        var feature = Api("a");
        feature.Complexity = 3;
        feature.ProposedComplexity = 2;

        feature.EditContent(null, null, null, FeatureLayer.Frontend);

        Assert.Equal(FeatureLayer.Frontend, feature.Layer);
        Assert.Null(feature.Complexity);
        Assert.Null(feature.ProposedComplexity);
    }

    [Fact]
    public void TheSameLayerSentAgain_KeepsTheScore()
    {
        var feature = Api("a");
        feature.Complexity = 3;

        feature.EditContent(null, null, null, FeatureLayer.Backend);

        Assert.Equal(3, feature.Complexity);
    }

    // ---- snapshot ----

    [Fact]
    public void ASnapshotWithoutLayers_KeepsTheHashItHadBeforeLayersExisted()
    {
        var featureId = Guid.NewGuid();
        var snapshot = new MvpSnapshot
        {
            Version = 1,
            DevCountAtLock = 2,
            Features = { new SnapshotFeature { FeatureId = featureId, Name = "a", Description = "d", Complexity = 2 } }
        };
        var before = $"version:1\ndev_count:2\nfeature:{featureId}|a|d|||{FeatureOrigin.FromCustomerMentioned}|2|Locked";
        snapshot.Features.Single().Origin = FeatureOrigin.FromCustomerMentioned;

        Assert.Equal(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(before))).ToLowerInvariant(),
            MvpSnapshotHasher.Compute(snapshot));

        snapshot.Features.Single().Layer = FeatureLayer.Backend;
        Assert.NotEqual(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(before))).ToLowerInvariant(),
            MvpSnapshotHasher.Compute(snapshot));
    }

    [Fact]
    public void TheNextVersionAndAChallengedFeature_CarryTheLayer()
    {
        var previous = new MvpSnapshot
        {
            Version = 1,
            Features = { new SnapshotFeature { FeatureId = Guid.NewGuid(), Name = "a", Layer = FeatureLayer.Frontend } }
        };

        var next = MvpSnapshotEvolution.NextVersion(previous, Guid.NewGuid(), devCount: 1);
        MvpSnapshotEvolution.AddFeature(
            next,
            new FeatureChallenge { Name = "export", Complexity = 2, Layer = FeatureLayer.Backend },
            SnapshotFeatureStatus.Locked);

        Assert.Equal([FeatureLayer.Frontend, FeatureLayer.Backend], next.Features.Select(f => f.Layer!.Value));
    }

    // ---- branch name ----

    [Theory]
    [InlineData(FeatureLayer.Frontend, "feature/fe-dat-lich-kham-1a2b3c4d-an")]
    [InlineData(FeatureLayer.Backend, "feature/be-dat-lich-kham-1a2b3c4d-an")]
    [InlineData(null, "feature/dat-lich-kham-1a2b3c4d-an")]
    public void TheBranchName_SaysWhichSideTheFeatureIs(FeatureLayer? layer, string expected)
    {
        var id = Guid.Parse("1a2b3c4d-0000-0000-0000-000000000000");

        Assert.Equal(expected, FeatureAssignmentPolicy.BranchNameFor(id, "Đặt lịch khám", "an", layer));
    }
}
