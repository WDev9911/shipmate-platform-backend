namespace ShipMate.Tests.RealAi;

/// <summary>
/// A test that calls the real AI provider: it spends the quota of the configured key and takes minutes, so a plain
/// <c>dotnet test</c> skips it. Run it on purpose with
/// <c>SHIPMATE_REAL_AI=1 dotnet test --filter "Category=RealAi"</c>.
/// </summary>
public sealed class RealAiFactAttribute : FactAttribute
{
    public const string Switch = "SHIPMATE_REAL_AI";

    public RealAiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(Switch) != "1")
        {
            Skip = $"Calls the real AI provider. Set {Switch}=1 and run with --filter \"Category=RealAi\".";
        }
    }
}
