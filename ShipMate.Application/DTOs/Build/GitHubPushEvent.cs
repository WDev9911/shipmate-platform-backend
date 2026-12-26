using System.Text.Json.Serialization;

namespace ShipMate.Application.DTOs.Build;

/// <summary>
/// The part of GitHub's push webhook that ShipMate reads; everything else in the payload is ignored. A payload without
/// the required parts is not a push and can't be read. A missing name or id reads as empty and simply matches nothing.
/// </summary>
public class GitHubPushEvent
{
    // refs/heads/{branch} for a branch, refs/tags/{tag} for a tag.
    [JsonPropertyName("ref")]
    public required string Ref { get; init; }

    // The commit the branch pointed to before the push; forty zeros when the push created the branch.
    [JsonPropertyName("before")]
    public string? Before { get; init; }

    // The commit the branch points to now; forty zeros when the push deleted the branch.
    [JsonPropertyName("after")]
    public required string After { get; init; }

    [JsonPropertyName("deleted")]
    public bool Deleted { get; init; }

    [JsonPropertyName("sender")]
    public required GitHubPushAccount Sender { get; init; }

    [JsonPropertyName("repository")]
    public required GitHubPushRepository Repository { get; init; }

    // Only on deliveries to a GitHub App's webhook, which is the one ShipMate is set up with.
    [JsonPropertyName("installation")]
    public GitHubPushInstallation? Installation { get; init; }
}

public class GitHubPushRepository
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("owner")]
    public GitHubPushAccount Owner { get; init; } = new();

    [JsonPropertyName("default_branch")]
    public string DefaultBranch { get; init; } = string.Empty;
}

public class GitHubPushAccount
{
    // The numeric id stays when the account is renamed; it is what User.GitHubId holds.
    [JsonPropertyName("id")]
    public long Id { get; init; }

    [JsonPropertyName("login")]
    public string Login { get; init; } = string.Empty;
}

public class GitHubPushInstallation
{
    [JsonPropertyName("id")]
    public long Id { get; init; }
}
