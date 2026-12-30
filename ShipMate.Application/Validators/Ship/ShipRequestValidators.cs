using FluentValidation;
using ShipMate.Application.DTOs.Ship;
using ShipMate.Domain.Policies;

namespace ShipMate.Application.Validators.Ship;

public class PublicShipCardQueryValidator : AbstractValidator<PublicShipCardQuery>
{
    public PublicShipCardQueryValidator()
    {
        // The upper bound keeps (page - 1) * pageSize inside an int.
        RuleFor(x => x.Page).InclusiveBetween(1, 1_000_000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 50);
    }
}

public class StartShipAttemptRequestValidator : AbstractValidator<StartShipAttemptRequest>
{
    public StartShipAttemptRequestValidator()
    {
        RuleFor(x => x.SnapshotVersion).GreaterThan(0);

        // Only the shape here. Whether the address is acceptable for production is SHIP_URL_INVALID, with a reason.
        RuleFor(x => x.Url).NotEmpty().MaximumLength(ProductionUrlPolicy.MaxLength);
    }
}
