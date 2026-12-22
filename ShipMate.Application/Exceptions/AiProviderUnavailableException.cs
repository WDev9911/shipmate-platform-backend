namespace ShipMate.Application.Exceptions;

public class AiProviderUnavailableException : AppException
{
    public override string ErrorCode => "AI_UNAVAILABLE";
    public override int StatusCode => 503;

    // The provider answered with a server error (500, 502, 503, 504): often an overload that passes within seconds, so
    // the same request may succeed if sent again. A timeout, a network error or an unreadable body is not.
    public bool Transient { get; }

    public AiProviderUnavailableException(bool transient = false)
        : base("The AI service is unavailable right now. Please try again in a moment.")
    {
        Transient = transient;
    }
}
