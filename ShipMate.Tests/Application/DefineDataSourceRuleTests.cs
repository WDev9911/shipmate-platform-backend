using ShipMate.Application.Ai.Define;

namespace ShipMate.Tests.Application;

public class DefineDataSourceRuleTests
{
    private static DefineFeatureOutput Feature(string id, params string[] creators) => new()
    {
        Id = id,
        DataSources = creators.Select(c => new DefineDataSourceOutput { Data = "danh sách", FeatureId = c }).ToList()
    };

    private static DefineAnalysisOutput Output(params DefineFeatureOutput[] features) => new() { Features = features.ToList() };

    [Fact]
    public void ADataCreator_BecomesADependency_Once_WhateverTheCase()
    {
        var view = Feature("n1", "N2", "n2");

        var unknown = DefineDataSourceRule.Link(Output(view, Feature("n2")), []);

        var link = Assert.Single(view.DependsOn);
        Assert.Equal("n2", link.FeatureId);
        Assert.Equal("danh sách", link.Reason);
        Assert.Empty(unknown);
    }

    [Fact]
    public void OwnBlankAndUnknownIds_AddNothing_AndOnlyUnknownOnesAreReported()
    {
        var view = Feature("n1", "n1", " ", "n9");

        var unknown = DefineDataSourceRule.Link(Output(view), []);

        Assert.Empty(view.DependsOn);
        Assert.Equal(["n1 -> n9"], unknown);
    }

    [Fact]
    public void AKeptCreatorLeftOutOfTheOutput_IsStillLinked()
    {
        var view = Feature("n1", "ABC");

        DefineDataSourceRule.Link(Output(view), ["abc"]);

        Assert.Equal("abc", Assert.Single(view.DependsOn).FeatureId);
    }

    [Fact]
    public void TheReverseDependsOn_GivesWayToTheDataLink()
    {
        var post = Feature("n2");
        post.DependsOn.Add(new DefineDependencyOutput { FeatureId = "n1" });
        var view = Feature("n1", "n2");

        DefineDataSourceRule.Link(Output(view, post), []);

        Assert.Empty(post.DependsOn);
        Assert.Equal("n2", Assert.Single(view.DependsOn).FeatureId);
    }

    [Fact]
    public void WhenEachNamesTheOther_BothLinksStayForTheCycleCheck()
    {
        var a = Feature("n1", "n2");
        var b = Feature("n2", "n1");

        DefineDataSourceRule.Link(Output(a, b), []);

        Assert.Single(a.DependsOn);
        Assert.Single(b.DependsOn);
    }
}
