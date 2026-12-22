using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Validators.ProductDefinitions;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

public class ValidatorTests
{
    private static CommittedFeatureChangeRequest ValidExclude() => new()
    {
        Action = FeatureChangeAction.Exclude,
        Reason = "Customer dropped it",
        CustomerNotifiedConfirmed = true
    };

    [Fact]
    public void ChangeRequest_ValidExclude_Passes()
    {
        Assert.True(new CommittedFeatureChangeRequestValidator().Validate(ValidExclude()).IsValid);
    }

    [Fact]
    public void ChangeRequest_EditOfTheAcceptanceCriteriaAlone_Passes()
    {
        var request = ValidExclude();
        request.Action = FeatureChangeAction.Edit;
        request.AcceptanceCriteria = "When I book, I see it.";

        Assert.True(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void AcceptanceCriteria_LongerThan1000_FailEveryEdit()
    {
        var tooLong = new string('x', 1001);
        var change = ValidExclude();
        change.Action = FeatureChangeAction.Edit;
        change.AcceptanceCriteria = tooLong;

        Assert.False(new CommittedFeatureChangeRequestValidator().Validate(change).IsValid);
        Assert.False(new UpdateFeatureRequestValidator().Validate(new UpdateFeatureRequest { AcceptanceCriteria = tooLong }).IsValid);
        Assert.True(new UpdateFeatureRequestValidator().Validate(new UpdateFeatureRequest { AcceptanceCriteria = new string('x', 1000) }).IsValid);
    }

    // ---- answers to the AI's clarifying questions (BE-2b) ----

    private static AnsweredQuestionDto Answered(string question = "Có cần tài khoản không?", string answer = "Có") =>
        new() { Question = question, Answer = answer };

    [Fact]
    public void Analyze_UpToFiveAnsweredQuestions_Pass()
    {
        var request = new AnalyzeProductDefinitionRequest
        {
            Instruction = "ưu tiên điện thoại",
            AnsweredQuestions = Enumerable.Range(0, 5).Select(_ => Answered()).ToList()
        };

        Assert.True(new AnalyzeProductDefinitionRequestValidator().Validate(request).IsValid);
        Assert.True(new AnalyzeProductDefinitionRequestValidator().Validate(new AnalyzeProductDefinitionRequest()).IsValid);
    }

    [Fact]
    public void Analyze_SixAnsweredQuestions_Fail()
    {
        var result = new AnalyzeProductDefinitionRequestValidator().Validate(
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = Enumerable.Range(0, 6).Select(_ => Answered()).ToList() });

        Assert.Contains(result.Errors, e => e.PropertyName == "AnsweredQuestions");
    }

    [Theory]
    [InlineData("", "Có")]
    [InlineData("Có cần tài khoản không?", " ")]
    public void Analyze_AnEmptyQuestionOrAnswer_Fails(string question, string answer)
    {
        Assert.False(new AnalyzeProductDefinitionRequestValidator().Validate(
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered(question, answer)] }).IsValid);
    }

    [Fact]
    public void Analyze_AQuestionOrAnswerOver300Characters_Fails()
    {
        var validator = new AnalyzeProductDefinitionRequestValidator();

        Assert.False(validator.Validate(new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered(question: new string('x', 301))] }).IsValid);
        Assert.False(validator.Validate(new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered(answer: new string('x', 301))] }).IsValid);
        Assert.True(validator.Validate(new AnalyzeProductDefinitionRequest { AnsweredQuestions = [Answered(new string('x', 300), new string('y', 300))] }).IsValid);
    }

    [Fact]
    public void Analyze_ANullAnsweredQuestion_Fails()
    {
        Assert.False(new AnalyzeProductDefinitionRequestValidator().Validate(
            new AnalyzeProductDefinitionRequest { AnsweredQuestions = [null!] }).IsValid);
    }

    [Fact]
    public void ChangeRequest_WithoutReason_Fails()
    {
        var request = ValidExclude();
        request.Reason = "";

        Assert.False(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void ChangeRequest_WithoutCustomerConfirmation_Fails()
    {
        var request = ValidExclude();
        request.CustomerNotifiedConfirmed = false;

        Assert.False(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void ChangeRequest_IncludeAction_Fails()
    {
        var request = ValidExclude();
        request.Action = FeatureChangeAction.Include;

        Assert.False(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void ChangeRequest_EditChangingNothing_Fails()
    {
        var request = ValidExclude();
        request.Action = FeatureChangeAction.Edit;

        Assert.False(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void ChangeRequest_EditWithName_Passes()
    {
        var request = ValidExclude();
        request.Action = FeatureChangeAction.Edit;
        request.Name = "New name";

        Assert.True(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void Constraints_AllPartsOptional()
    {
        Assert.True(new UpdateProjectConstraintsRequestValidator().Validate(new UpdateProjectConstraintsRequest()).IsValid);
    }

    [Fact]
    public void Constraints_PartOver5000Characters_Fails()
    {
        var request = new UpdateProjectConstraintsRequest { Team = new string('x', 5001) };

        Assert.False(new UpdateProjectConstraintsRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void Constraints_PartAt5000Characters_Passes()
    {
        var request = new UpdateProjectConstraintsRequest { Company = new string('x', 5000) };

        Assert.True(new UpdateProjectConstraintsRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void Challenge_LayerIsOptional_ButMustBeKnownWhenGiven()
    {
        var validator = new SubmitChallengeRequestValidator();
        var request = new SubmitChallengeRequest { Name = "n", Description = "d", Reason = "r" };

        Assert.True(validator.Validate(request).IsValid);

        request.Layer = (ShipMate.Domain.Enums.FeatureLayer)7;
        Assert.False(validator.Validate(request).IsValid);

        request.Layer = ShipMate.Domain.Enums.FeatureLayer.Backend;
        Assert.True(validator.Validate(request).IsValid);
    }

    [Fact]
    public void ChangeRequest_ThatOnlyChangesTheLayer_Passes()
    {
        var request = new CommittedFeatureChangeRequest
        {
            Action = ShipMate.Domain.Enums.FeatureChangeAction.Edit,
            Reason = "r",
            CustomerNotifiedConfirmed = true,
            Layer = ShipMate.Domain.Enums.FeatureLayer.Frontend
        };

        Assert.True(new CommittedFeatureChangeRequestValidator().Validate(request).IsValid);
    }

    [Fact]
    public void EveryFeatureRequest_RejectsAnUnknownLayer()
    {
        var unknown = (ShipMate.Domain.Enums.FeatureLayer)7;

        Assert.False(new CreateCommittedFeatureRequestValidator()
            .Validate(new CreateCommittedFeatureRequest { Name = "n", Layer = unknown }).IsValid);
        Assert.False(new UpdateCommittedFeatureRequestValidator()
            .Validate(new UpdateCommittedFeatureRequest { Name = "n", Layer = unknown }).IsValid);
        Assert.False(new UpdateFeatureRequestValidator()
            .Validate(new UpdateFeatureRequest { Name = "n", Layer = unknown }).IsValid);
    }
}
