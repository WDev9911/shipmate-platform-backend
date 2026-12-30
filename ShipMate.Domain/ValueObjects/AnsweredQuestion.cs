namespace ShipMate.Domain.ValueObjects;

/// <summary>A DEFINE clarifying question the developer answered or skipped.</summary>
public class AnsweredQuestion
{
    public string Question { get; set; } = string.Empty;

    // Null when the developer skipped the question.
    public string? Answer { get; set; }

    public string? FeatureName { get; set; }
    public DateTime AnsweredAt { get; set; }
}
