using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace ShipMate.API.Middlewares;

/// <summary>
/// Limits, per IP address, the requests that guess a password or a code, or that send an email. Every request counts,
/// also a successful one, and the endpoints of one policy share the same allowance. It is kept in memory, so it starts
/// again with the server. Codes are limited per account as well (OtpAttemptPolicy), whatever the address.
/// </summary>
public static class AuthRateLimits
{
    public const string Guess = "auth-guess";
    public const string Mail = "auth-mail";

    public static IServiceCollection AddAuthRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        // Configurable because many people can share one address (a school network, one Vite server).
        var guessLimit = ReadLimit(configuration, "RateLimits:AuthGuess", defaultLimit: 30);
        var mailLimit = ReadLimit(configuration, "RateLimits:AuthMail", defaultLimit: 10);

        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(Guess, context => PerAddress(context, guessLimit, TimeSpan.FromMinutes(5)));
            options.AddPolicy(Mail, context => PerAddress(context, mailLimit, TimeSpan.FromMinutes(10)));
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRejectionAsync;
        });
    }

    // Stops the server at startup: a wrong value must not turn the limit off, or refuse every sign-in.
    private static int ReadLimit(IConfiguration configuration, string key, int defaultLimit)
    {
        var limit = configuration.GetValue(key, defaultLimit);
        return limit >= 1 ? limit : throw new InvalidOperationException($"{key} must be at least 1.");
    }

    // The address of the connection, never X-Forwarded-For: anyone can send that header. Behind a proxy, configure
    // UseForwardedHeaders to trust only that proxy, or everyone shares the proxy's allowance.
    private static RateLimitPartition<string> PerAddress(HttpContext context, int limit, TimeSpan window)
    {
        var address = context.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4(); // The same client, reached through an IPv6 socket.
        }

        return RateLimitPartition.GetFixedWindowLimiter(address?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = window
        });
    }

    // A refused request never reaches GlobalExceptionHandler, so the same kind of answer is written here.
    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;
        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = ReasonPhrases.GetReasonPhrase(StatusCodes.Status429TooManyRequests),
            Detail = "Too many requests. Please try again later.",
            Instance = httpContext.Request.Path
        };
        problemDetails.Extensions["errorCode"] = "RATE_LIMITED";

        // .NET 8 gives the length of the window here, not what is left of it: the latest time the limit ends.
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            httpContext.Response.Headers.RetryAfter =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);

            // In the body too, as SHIP_RATE_LIMITED does: a page from another origin can't read that header.
            problemDetails.Extensions["details"] = new { RetryAfter = DateTime.UtcNow + retryAfter };
        }

        await httpContext.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails
        });
    }
}
