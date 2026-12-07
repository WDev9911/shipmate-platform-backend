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
    public void Challenge_NeedsAKnownLayer()
    {
        var validator = new SubmitChallengeRequestValidator();
        var request = new SubmitChallengeRequest { Name = "n", Description = "d", Reason = "r" };

        Assert.False(validator.Validate(request).IsValid);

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
