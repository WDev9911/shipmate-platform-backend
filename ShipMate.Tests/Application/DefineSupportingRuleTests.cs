using ShipMate.Application.Ai.Define;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// DEFINE spec step 2.2: a supporting feature no primary feature is linked to is proposed for cutting.
public class DefineSupportingRuleTests
{
    private const string Committed = "committed-1";
    private const string Kept = "kept-1";

    private static DefineFeatureOutput Item(
        string id,
        FeatureRole role = FeatureRole.Primary,
        AiVerdict verdict = AiVerdict.Required,
        params string[] dependsOn) => new()
    {
        Id = id,
        Role = role,
        AiAssessment = new DefineAiAssessmentOutput { Verdict = verdict, Reason = "AI reason" },
        DependsOn = dependsOn.Select(d => new DefineDependencyOutput { FeatureId = d }).ToList()
    };

    private static IReadOnlyList<string> Cut(params DefineFeatureOutput[] features) =>
        DefineSupportingRule.CutUnlinked(new DefineAnalysisOutput { Features = features.ToList() }, [Committed, Kept]);

    [Fact]
    public void SupportingFeatureNoPrimaryNeeds_IsCut_KeepingWhatTheAiSaid()
    {
        var report = Item("n1", FeatureRole.Supporting);

        Assert.Equal(["n1"], Cut(Item(Committed), report));
        Assert.Equal(AiVerdict.NotRequired, report.AiAssessment.Verdict);
        Assert.StartsWith(DefineSupportingRule.CutReason, report.AiAssessment.Reason);
        Assert.EndsWith("AI reason", report.AiAssessment.Reason);
    }

    [Fact]
    public void SupportingFeaturesLinkedOnlyToEachOther_AreBothCut()
    {
        var cut = Cut(
            Item(Committed),
            Item("n1", FeatureRole.Supporting),
            Item("n2", FeatureRole.Supporting, dependsOn: "n1"));

        Assert.Equal(["n1", "n2"], cut);
    }

    [Fact]
    public void ASupportingFeatureLinkedOnlyToACutOne_IsCut_AndTheCutOneKeepsItsReason()
    {
        var payment = Item("n1", verdict: AiVerdict.NotRequired);

        var cut = Cut(Item(Committed), payment, Item("n2", FeatureRole.Supporting, dependsOn: "n1"));

        Assert.Equal(["n2"], cut);
        Assert.Equal("AI reason", payment.AiAssessment.Reason);
    }

    [Fact]
    public void KeptSupportingFeatureNoPrimaryNeeds_IsLeftAlone() =>
        Assert.Empty(Cut(Item(Committed), Item(Kept, FeatureRole.Supporting)));

    [Fact]
    public void TheScreenOfASupportingRole_CountsThroughTheApiItUses() =>
        Assert.Empty(Cut(
            Item(Committed, dependsOn: "n1"),
            Item("n1", FeatureRole.Supporting),
            Item("n2", FeatureRole.Supporting, dependsOn: "n1")));

    [Fact]
    public void SupportingWorkThatComesAfterThePrimaryOne_IsKept()
    {
        // The librarian approves a request that was made, records the return after approving, and has a screen for it.
        var cut = Cut(
            Item(Committed),
            Item("n3", FeatureRole.Supporting, dependsOn: "n2"),
            Item("n2", FeatureRole.Supporting, dependsOn: "n1"),
            Item("n1", FeatureRole.Supporting, dependsOn: Committed));

        Assert.Empty(cut);
    }

    [Fact]
    public void ACommittedFeatureTheAiWouldCut_StillCountsAsALink() =>
        Assert.Empty(Cut(
            Item(Committed, verdict: AiVerdict.NotRequired),
            Item("n1", FeatureRole.Supporting, dependsOn: Committed)));
}
