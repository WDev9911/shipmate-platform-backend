using System.Text.Json.Serialization;

namespace ShipMate.Application.DTOs.Build;

/// <summary>
/// The part of GitHub's pull_request webhook that ShipMate reads; everything else in the payload is ignored. A payload
/// without the required parts is not a pull request event and can't be read.
/// </summary>
public class GitHubPullRequestEvent
{
    // "opened", "synchronize", "closed"…: a merge is "closed" with the pull request merged.
    [JsonPropertyName("action")]
    public required string Action { get; init; }

    [JsonPropertyName("pull_request")]
    public required GitHubPullRequest PullRequest { get; init; }

    [JsonPropertyName("repository")]
    public required GitHubPushRepository Repository { get; init; }

    // Only on deliveries to a GitHub App's webhook, which is the one ShipMate is set up with.
    [JsonPropertyName("installation")]
    public GitHubPushInstallation? Installation { get; init; }
}

public class GitHubPullRequest
{
    [JsonPropertyName("number")]
    public int Number { get; init; }

    [JsonPropertyName("merged")]
    public bool Merged { get; init; }

    [JsonPropertyName("base")]
    public GitHubPullRequestBase Base { get; init; } = new();
}

public class GitHubPullRequestBase
{
    // The branch the pull request goes into.
    [JsonPropertyName("ref")]
    public string Ref { get; init; } = string.Empty;
}
