using ShipMate.Application.Ai.Define;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// The link between the frontend and backend halves the AI declares with other_side.
public class DefineSideLinksTests
{
    private static DefineFeatureOutput Item(
        string id,
        FeatureLayer layer,
        string? otherSide = null,
        AiVerdict verdict = AiVerdict.Required,
        params string[] dependsOn) => new()
    {
        Id = id,
        Layer = layer,
        OtherSide = otherSide,
        AiAssessment = new DefineAiAssessmentOutput { Verdict = verdict },
        DependsOn = dependsOn.Select(d => new DefineDependencyOutput { FeatureId = d }).ToList()
    };

    private static string[] LinksAfter(params DefineFeatureOutput[] features)
    {
        DefineSideLinks.Add(new DefineAnalysisOutput { Features = features.ToList() });
        return features.SelectMany(f => f.DependsOn.Select(d => $"{f.Id}>{d.FeatureId}")).ToArray();
    }

    [Theory]
    [InlineData("api", null)]
    [InlineData(null, "screen")]
    [InlineData("api", "screen")]
    public void MissingLink_IsAddedOnce_FromTheFrontendToTheBackend(string? screenSays, string? apiSays)
    {
        var links = LinksAfter(
            Item("screen", FeatureLayer.Frontend, screenSays),
            Item("api", FeatureLayer.Backend, apiSays));

        Assert.Equal(["screen>api"], links);
    }

    [Fact]
    public void LinkAlreadyThere_ThroughAnotherFeature_IsNotRepeated()
    {
        var links = LinksAfter(
            Item("screen", FeatureLayer.Frontend, "api", dependsOn: "login"),
            Item("login", FeatureLayer.Backend, dependsOn: "api"),
            Item("api", FeatureLayer.Backend));

        Assert.Equal(["screen>login", "login>api"], links);
    }

    [Fact]
    public void BackendWaitingForTheFrontend_IsLeftAlone_SoNoCycleAppears()
    {
        var links = LinksAfter(
            Item("screen", FeatureLayer.Frontend, "api"),
            Item("api", FeatureLayer.Backend, dependsOn: "screen"));

        Assert.Equal(["api>screen"], links);
    }

    [Theory]
    [InlineData("unknown", FeatureLayer.Backend, AiVerdict.Required)]
    [InlineData("api", FeatureLayer.Frontend, AiVerdict.Required)]
    [InlineData("api", FeatureLayer.Backend, AiVerdict.NotRequired)]
    public void OtherSideThatCannotBeTheOtherHalf_AddsNothing(string otherSide, FeatureLayer otherLayer, AiVerdict otherVerdict)
    {
        var links = LinksAfter(
            Item("screen", FeatureLayer.Frontend, otherSide),
            Item("api", otherLayer, verdict: otherVerdict));

        Assert.Empty(links);
    }
}
