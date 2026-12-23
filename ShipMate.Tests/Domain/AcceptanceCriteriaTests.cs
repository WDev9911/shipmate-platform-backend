using System.Security.Cryptography;
using System.Text;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.Policies;

namespace ShipMate.Tests.Domain;

// BE-2a: acceptance criteria say how the team will know a feature is done. They travel with the feature into the
// snapshot and VERIFY, warn when missing, and never change the hash of a snapshot sealed without them.
public class AcceptanceCriteriaTests
{
    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // ---- editing ----

    [Fact]
    public void Edit_SetsTheCriteria_TrimmedAndKeepsTheComplexityScore()
    {
        var feature = TestData.Feature("booking");
        feature.ProposedComplexity = 2;
        feature.Complexity = 3;

        feature.EditContent(null, null, null, acceptanceCriteria: "  When I pick a free slot, it is booked for me.  ");

        Assert.Equal("When I pick a free slot, it is booked for me.", feature.AcceptanceCriteria);
        Assert.Equal(3, feature.Complexity);
        Assert.Equal(2, feature.ProposedComplexity);
    }

    [Fact]
    public void Edit_WithoutCriteria_LeavesThemAsTheyWere()
    {
        var feature = TestData.Feature("booking");
        feature.AcceptanceCriteria = "When I book, I see the booking.";

        feature.EditContent("Booking", null, null);

        Assert.Equal("When I book, I see the booking.", feature.AcceptanceCriteria);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Edit_WithBlankCriteria_ClearsThem(string blank)
    {
        var feature = TestData.Feature("booking");
        feature.AcceptanceCriteria = "When I book, I see the booking.";

        feature.EditContent(null, null, null, acceptanceCriteria: blank);

        Assert.Null(feature.AcceptanceCriteria);
    }

    // ---- ready for Lock: every included feature needs criteria ----

    [Fact]
    public void AFeatureWithoutCriteria_IsListed_AndBlocksReadyForLock()
    {
        var withCriteria = TestData.Feature("with");
        withCriteria.AcceptanceCriteria = "When I open it, it works.";
        var without = TestData.Feature("without");
        var excluded = TestData.Feature("cut", status: FeatureStatus.Excluded);

        var readiness = ProductDefinitionReadinessPolicy.Evaluate(TestData.Definition(withCriteria, without, excluded));

        Assert.False(readiness.IsReady);
        Assert.Equal([without], readiness.FeaturesWithoutAcceptanceCriteria);
    }

    // ---- snapshot ----

    [Fact]
    public void ASnapshotWithoutCriteria_KeepsTheHashItHadBeforeCriteriaExisted()
    {
        var featureId = Guid.NewGuid();
        var snapshot = new MvpSnapshot
        {
            Version = 1,
            DevCountAtLock = 2,
            Features =
            {
                new SnapshotFeature
                {
                    FeatureId = featureId, Name = "a", Description = "d", Complexity = 2, Layer = FeatureLayer.Backend,
                    Origin = FeatureOrigin.FromAi
                }
            }
        };
        var before = $"version:1\ndev_count:2\nfeature:{featureId}|a|d|||{FeatureOrigin.FromAi}|2|Locked|Backend";

        Assert.Equal(Sha(before), MvpSnapshotHasher.Compute(snapshot));

        snapshot.Features.Single().AcceptanceCriteria = "When I open it, it works.";
        Assert.NotEqual(Sha(before), MvpSnapshotHasher.Compute(snapshot));
    }

    // Criteria that spell a layer must not hash like a snapshot that has that layer and no criteria.
    [Fact]
    public void CriteriaThatReadLikeALayer_DoNotHashLikeThatLayer()
    {
        var featureId = Guid.NewGuid();
        MvpSnapshot Snapshot(FeatureLayer? layer, string? criteria) => new()
        {
            Version = 1,
            Features = { new SnapshotFeature { FeatureId = featureId, Name = "a", Layer = layer, AcceptanceCriteria = criteria } }
        };

        Assert.NotEqual(
            MvpSnapshotHasher.Compute(Snapshot(FeatureLayer.Backend, null)),
            MvpSnapshotHasher.Compute(Snapshot(null, "Backend")));
    }

    [Fact]
    public void TheNextVersion_CarriesTheCriteria()
    {
        var previous = new MvpSnapshot
        {
            Version = 1,
            Features =
            {
                new SnapshotFeature { FeatureId = Guid.NewGuid(), Name = "a", AcceptanceCriteria = "When I book, I see it." },
                new SnapshotFeature { FeatureId = Guid.NewGuid(), Name = "b" }
            }
        };

        var next = MvpSnapshotEvolution.NextVersion(previous, Guid.NewGuid(), devCount: 1);

        Assert.Equal(["When I book, I see it.", null], next.Features.Select(f => f.AcceptanceCriteria));
    }
}
