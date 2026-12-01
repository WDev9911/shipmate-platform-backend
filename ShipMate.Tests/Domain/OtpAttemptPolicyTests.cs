using ShipMate.Domain.Policies;

namespace ShipMate.Tests.Domain;

public class OtpAttemptPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FirstFailure_OpensAOneHourWindow() =>
        Assert.Equal((1, Now.AddHours(1)), OtpAttemptPolicy.AfterFailure(0, null, Now));

    [Fact]
    public void LaterFailures_AreCountedWithoutMovingTheEndOfTheWindow() =>
        Assert.Equal((4, Now.AddMinutes(1)), OtpAttemptPolicy.AfterFailure(3, Now.AddMinutes(1), Now));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void AFailureOnceTheWindowHasEnded_StartsANewOne(int secondsUntilTheEnd) =>
        Assert.Equal((1, Now.AddHours(1)), OtpAttemptPolicy.AfterFailure(5, Now.AddSeconds(secondsUntilTheEnd), Now));

    [Theory]
    [InlineData(4, 60, false)]
    [InlineData(5, 60, true)]
    [InlineData(6, 60, true)]
    [InlineData(5, 1, true)]
    [InlineData(5, 0, false)]
    [InlineData(5, -1, false)]
    public void Blocked_FromTheFifthFailureUntilTheWindowEnds(int failedAttempts, int secondsUntilTheEnd, bool blocked) =>
        Assert.Equal(blocked, OtpAttemptPolicy.IsBlocked(failedAttempts, Now.AddSeconds(secondsUntilTheEnd), Now));

    [Fact]
    public void NotBlocked_WithoutAWindow() => Assert.False(OtpAttemptPolicy.IsBlocked(0, null, Now));
}
