using System.Threading.RateLimiting;

namespace ShipMate.API.Middlewares;

/// <summary>
/// Limits, per IP address, the requests that guess a password or a code, or that send an email. Every request counts,
/// also a successful one, and the endpoints of one policy share the same allowance. It is kept in memory, so it starts
/// again with the server. Codes are limited per account as well (OtpAttemptPolicy), whatever the address.
/// The list of public Ship Cards, which anyone can read, is limited here too.
/// </summary>
public static class AuthRateLimits
{
    public const string Guess = "auth-guess";
    public const string Mail = "auth-mail";
    public const string PublicRead = "public-read";

    public static IServiceCollection AddAuthRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        // Configurable because many people can share one address (a school network, one Vite server).
        var guessLimit = RateLimitResponses.ReadLimit(configuration, "RateLimits:AuthGuess", defaultLimit: 30);
        var mailLimit = RateLimitResponses.ReadLimit(configuration, "RateLimits:AuthMail", defaultLimit: 10);

        var readLimit = RateLimitResponses.ReadLimit(configuration, "RateLimits:PublicRead", defaultLimit: 120);

        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(Guess, context => PerAddress(context, guessLimit, TimeSpan.FromMinutes(5)));
            options.AddPolicy(Mail, context => PerAddress(context, mailLimit, TimeSpan.FromMinutes(10)));
            options.AddPolicy(PublicRead, context => PerAddress(context, readLimit, TimeSpan.FromMinutes(1)));
            options.AnswerWithProblemDetails();
        });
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
}
