using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace ShipMate.API.Middlewares;

/// <summary>What every rate limit policy of the API shares: how its limit is read and how a refusal is answered.</summary>
public static class RateLimitResponses
{
    public const string RateLimitedCode = "RATE_LIMITED";

    // Stops the server at startup: a wrong value must not turn the limit off, or refuse every request.
    public static int ReadLimit(IConfiguration configuration, string key, int defaultLimit)
    {
        var limit = configuration.GetValue(key, defaultLimit);
        return limit >= 1 ? limit : throw new InvalidOperationException($"{key} must be at least 1.");
    }

    // Set by every policy group, so none of them depends on another being registered first.
    public static void AnswerWithProblemDetails(this RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = WriteRejectionAsync;
    }

    // A refused request never reaches GlobalExceptionHandler, so the same kind of answer is written here.
    public static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;
        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = ReasonPhrases.GetReasonPhrase(StatusCodes.Status429TooManyRequests),
            Detail = "Too many requests. Please try again later.",
            Instance = httpContext.Request.Path
        };
        problemDetails.Extensions["errorCode"] = RateLimitedCode;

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
