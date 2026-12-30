using FluentValidation;
using ShipMate.Application.DTOs.Build;

namespace ShipMate.Application.Validators.Build;

public class BuildSubmissionQueryValidator : AbstractValidator<BuildSubmissionQuery>
{
    public BuildSubmissionQueryValidator()
    {
        // The upper bound keeps (page - 1) * pageSize inside an int.
        RuleFor(x => x.Page).InclusiveBetween(1, 1_000_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 50);
    }
}
