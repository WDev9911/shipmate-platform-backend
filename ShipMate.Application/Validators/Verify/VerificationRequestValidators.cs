using FluentValidation;
using ShipMate.Application.DTOs.Verify;
using ShipMate.Domain.Entities;

namespace ShipMate.Application.Validators.Verify;

public class CheckVerificationItemRequestValidator : AbstractValidator<CheckVerificationItemRequest>
{
    public CheckVerificationItemRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(500);
    }
}

public class SetVerificationItemApplicabilityRequestValidator : AbstractValidator<SetVerificationItemApplicabilityRequest>
{
    public SetVerificationItemApplicabilityRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(10).MaximumLength(500)
            .When(x => !x.Applicable)
            .WithMessage("Give a reason (10 to 500 characters) for skipping this check.");
    }
}

public class ReportNeedsFixRequestValidator : AbstractValidator<ReportNeedsFixRequest>
{
    public ReportNeedsFixRequestValidator()
    {
        RuleFor(x => x.Note)
            .Must(note => note?.Trim().Length is >= VerificationNeedsFix.MinimumTextLength and <= VerificationNeedsFix.MaximumTextLength)
            .WithMessage("Say what did not work (10 to 500 characters).");
    }
}

public class DismissNeedsFixRequestValidator : AbstractValidator<DismissNeedsFixRequest>
{
    public DismissNeedsFixRequestValidator()
    {
        RuleFor(x => x.Reason)
            .Must(reason => reason?.Trim().Length is >= VerificationNeedsFix.MinimumTextLength and <= VerificationNeedsFix.MaximumTextLength)
            .WithMessage("Say why the report does not hold (10 to 500 characters).");
    }
}

public class MoveVerificationFeatureRequestValidator : AbstractValidator<MoveVerificationFeatureRequest>
{
    public MoveVerificationFeatureRequestValidator()
    {
        RuleFor(x => x.ItemKey).NotEmpty();
    }
}
