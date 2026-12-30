using System.IdentityModel.Tokens.Jwt;
using System.Threading.RateLimiting;

namespace ShipMate.API.Middlewares;

/// <summary>
/// Limits, per signed-in user, the requests that make the AI work: the DEFINE analysis, the LOCK complexity proposal,
/// and the drafting, complexity scoring and replacement check of a Feature Challenge. They share one allowance, every request
/// counts (also one that fails), and it is kept in memory, so it starts again with the server. A retry the server makes
/// on its own after a provider outage is not a request, so it is not counted.
/// </summary>
public static class AiRateLimits
{
    public const string Ai = "ai";

    // A fixed window: around the boundary of two windows a user can get up to twice the limit in a row.
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static IServiceCollection AddAiRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        // Configurable so a demo day can allow more than everyday use.
        var limit = RateLimitResponses.ReadLimit(configuration, "RateLimits:Ai", defaultLimit: 10);

        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(Ai, context => PerUser(context, limit, Window));
            options.AnswerWithProblemDetails();
        });
    }

    // Only an identity that authentication has already validated: UseRateLimiter must come after UseAuthentication.
    // Never the subject of a token nobody checked, or anyone could spend someone else's allowance. A caller without one
    // is not counted here; authorization turns them away before the AI runs.
    public static RateLimitPartition<string> PerUser(HttpContext context, int limit, TimeSpan window)
    {
        var userId = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            : null;
        if (string.IsNullOrEmpty(userId))
        {
            return RateLimitPartition.GetNoLimiter(string.Empty);
        }

        return RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = window
        });
    }
}
