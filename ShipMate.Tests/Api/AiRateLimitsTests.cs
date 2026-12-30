using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ShipMate.API.Controllers;
using ShipMate.API.Middlewares;

namespace ShipMate.Tests.Api;

// BE-1: the endpoints that make the AI work share one allowance per signed-in user, answered like the auth limits.
public class AiRateLimitsTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private static HttpContext SignedIn(string? userId)
    {
        var context = new DefaultHttpContext();
        if (userId is not null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, userId)], "Bearer"));
        }

        return context;
    }

    private static PartitionedRateLimiter<HttpContext> Limiter(int limit) =>
        PartitionedRateLimiter.Create<HttpContext, string>(context => AiRateLimits.PerUser(context, limit, Window));

    [Fact]
    public void OneUser_GetsTheLimit_ThenIsRefused()
    {
        using var limiter = Limiter(limit: 3);
        var alice = SignedIn("alice");

        var leases = Enumerable.Range(0, 4).Select(_ => limiter.AttemptAcquire(alice)).ToList();

        Assert.Equal([true, true, true, false], leases.Select(l => l.IsAcquired));
    }

    [Fact]
    public void AUserWhoIsRefused_DoesNotUseUpAnotherUsersAllowance()
    {
        using var limiter = Limiter(limit: 2);
        var alice = SignedIn("alice");
        for (var i = 0; i < 3; i++)
        {
            limiter.AttemptAcquire(alice);
        }

        Assert.True(limiter.AttemptAcquire(SignedIn("bob")).IsAcquired);
        Assert.False(limiter.AttemptAcquire(alice).IsAcquired);
    }

    // An identity nobody validated must not spend anyone's allowance: such a caller is not counted at all, and
    // authorization turns them away.
    [Fact]
    public void ACallerWithoutAValidatedIdentity_IsNotCounted()
    {
        using var limiter = Limiter(limit: 1);
        var notValidated = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, "alice")]))
        };

        Assert.All(Enumerable.Range(0, 5), _ => Assert.True(limiter.AttemptAcquire(SignedIn(null)).IsAcquired));
        Assert.All(Enumerable.Range(0, 5), _ => Assert.True(limiter.AttemptAcquire(notValidated).IsAcquired));
        Assert.True(limiter.AttemptAcquire(SignedIn("alice")).IsAcquired);
    }

    [Fact]
    public async Task ARefusal_Is429_WithRateLimited_AndWhenToTryAgain()
    {
        var context = SignedIn("alice");
        context.RequestServices = new ServiceCollection().AddLogging().AddProblemDetails().BuildServiceProvider();
        context.Response.Body = new MemoryStream();
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        using var limiter = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions { PermitLimit = 1, Window = Window });
        limiter.AttemptAcquire();
        using var refused = limiter.AttemptAcquire();
        var before = DateTime.UtcNow;

        await RateLimitResponses.WriteRejectionAsync(new OnRejectedContext { HttpContext = context, Lease = refused }, default);

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal(429, body.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("RATE_LIMITED", body.RootElement.GetProperty("errorCode").GetString());
        var retryAfter = body.RootElement.GetProperty("details").GetProperty("retryAfter").GetDateTime();
        Assert.Equal(DateTimeKind.Utc, retryAfter.Kind);
        Assert.InRange(retryAfter, before, before + Window + TimeSpan.FromSeconds(5));
        Assert.Equal("600", context.Response.Headers.RetryAfter.ToString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    public void ALimitBelowOne_StopsTheServerAtStartup(string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["RateLimits:Ai"] = value })
            .Build();

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddAiRateLimits(configuration));
    }

    // The endpoints that call the AI, and only those: confirming a challenge's complexity by hand costs no AI call.
    [Theory]
    [InlineData(typeof(ProductDefinitionController), nameof(ProductDefinitionController.Analyze), true)]
    [InlineData(typeof(ProductDefinitionController), nameof(ProductDefinitionController.AskQuestions), true)]
    [InlineData(typeof(FeatureComplexityController), nameof(FeatureComplexityController.Propose), true)]
    [InlineData(typeof(FeatureChallengeController), nameof(FeatureChallengeController.Submit), true)]
    [InlineData(typeof(FeatureChallengeController), nameof(FeatureChallengeController.Draft), true)]
    [InlineData(typeof(FeatureChallengeController), nameof(FeatureChallengeController.CheckReplacement), true)]
    [InlineData(typeof(FeatureChallengeController), nameof(FeatureChallengeController.ConfirmComplexity), false)]
    [InlineData(typeof(FeatureComplexityController), nameof(FeatureComplexityController.Set), false)]
    public void TheAiEndpoints_ShareTheAiPolicy(Type controller, string action, bool limited)
    {
        var policy = controller.GetMethod(action)!.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName;

        Assert.Equal(limited ? AiRateLimits.Ai : null, policy);
    }
}
