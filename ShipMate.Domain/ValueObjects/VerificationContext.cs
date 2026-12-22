namespace ShipMate.Domain.ValueObjects;

/// <summary>
/// What BUILD says about one feature right now. <c>ApprovedSha</c> and <c>AuthorUserId</c> are set only while the
/// newest submission is approved; <c>LastApprovedAt</c> is the latest approval it ever had.
/// </summary>
public record FeatureBuildFact(string? ApprovedSha, Guid? AuthorUserId, DateTime? LastApprovedAt);

/// <summary>
/// Everything outside a Verification Checklist that decides what its ticks and confirmations are still worth. It is
/// built anew for every read, so nothing has to be rewritten when the team or the code changes.
/// </summary>
/// <param name="ActiveMemberIds">Active members of the workspace.</param>
/// <param name="CountingMemberIds">Active members whose account is not locked: only their word counts.</param>
/// <param name="ShippedVerificationAt">
/// Set once the version is shipped: its list then stands as it was and is no longer judged against the present.
/// </param>
/// <param name="NeedsFixFeatureIds">Features reported as not working as approved: they are not verified until that is settled.</param>
public record VerificationContext(
    IReadOnlySet<Guid> ActiveMemberIds,
    IReadOnlySet<Guid> CountingMemberIds,
    IReadOnlyDictionary<Guid, FeatureBuildFact> Features,
    DateTime? ShippedVerificationAt = null,
    IReadOnlySet<Guid>? NeedsFixFeatureIds = null)
{
    // Two different people, so somebody other than the author has tried it; a team of one can only check itself.
    public int RequiredConfirmations => Math.Clamp(CountingMemberIds.Count, 1, 2);
}
