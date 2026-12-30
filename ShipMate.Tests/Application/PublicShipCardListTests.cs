using System.Reflection;
using Microsoft.AspNetCore.RateLimiting;
using ShipMate.API.Controllers;
using ShipMate.API.Middlewares;
using ShipMate.Application.DTOs.Ship;
using ShipMate.Application.Validators.Ship;

namespace ShipMate.Tests.Application;

public class PublicShipCardListTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 50, true)]
    [InlineData(1, 51, false)]
    [InlineData(1, 0, false)]
    [InlineData(0, 20, false)]
    [InlineData(1_000_001, 20, false)]
    public void OnlyAReasonablePageIsAccepted(int page, int pageSize, bool valid)
    {
        var result = new PublicShipCardQueryValidator().Validate(new PublicShipCardQuery { Page = page, PageSize = pageSize });

        Assert.Equal(valid, result.IsValid);
    }

    [Theory]
    [InlineData(nameof(ShipCardsController.GetAll))]
    [InlineData(nameof(ShipCardsController.Verify))]
    public void TheCostlyAnonymousEndpoints_AreRateLimited(string action) =>
        Assert.Equal(
            AuthRateLimits.PublicRead,
            typeof(ShipCardsController).GetMethod(action)!.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName);
}
