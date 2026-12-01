namespace ShipMate.Domain.Policies;

/// <summary>
/// A 6-digit code can be guessed, so wrong guesses are limited. They are counted per account, not per code:
/// otherwise asking for a new code would give more guesses. The first wrong code opens a window; after the last
/// allowed one, every code is refused (even the right one) until that window ends.
/// </summary>
public static class OtpAttemptPolicy
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    public static bool IsBlocked(int failedAttempts, DateTime? windowEndsAt, DateTime now) =>
        failedAttempts >= MaxFailedAttempts && windowEndsAt > now;

    public static (int FailedAttempts, DateTime WindowEndsAt) AfterFailure(int failedAttempts, DateTime? windowEndsAt, DateTime now) =>
        windowEndsAt is { } endsAt && endsAt > now ? (failedAttempts + 1, endsAt) : (1, now + Window);
}
