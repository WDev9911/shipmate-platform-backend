namespace ShipMate.Domain.Common;

/// <summary>The kinds of event written to the audit trail. SHIP reads these names, so they don't change.</summary>
public static class AuditTypes
{
    // LOCK
    public const string SnapshotLocked = "SNAPSHOT_LOCKED";
    public const string FeatureReleased = "FEATURE_RELEASED";
    public const string DeadlineChanged = "DEADLINE_CHANGED";
    public const string ScopeChange = "SCOPE_CHANGE";
    public const string BackupClaimed = "BACKUP_FEATURE_CLAIMED";

    // BUILD
    public const string ScopeBypass = "SCOPE_BYPASS";
    public const string SoloOverrideLogged = "SOLO_OVERRIDE_LOGGED";
    public const string SelfOverrideLogged = "SELF_OVERRIDE_LOGGED";
    public const string SystemAlert = "SYSTEM_ALERT";
    public const string DirectPushDetected = "DIRECT_PUSH_DETECTED";
    public const string RepoUnlinked = "REPO_UNLINKED";
    public const string ThresholdChanged = "THRESHOLD_CHANGED";
    public const string GovernanceDilution = "GOVERNANCE_DILUTION";

    // VERIFY
    public const string VerifyItemNotApplicable = "VERIFY_ITEM_NOT_APPLICABLE";
    public const string VerifyCompleted = "VERIFY_COMPLETED";
    public const string NeedsFixReported = "NEEDS_FIX_REPORTED";
    public const string NeedsFixWithdrawn = "NEEDS_FIX_WITHDRAWN";
    public const string NeedsFixDismissed = "NEEDS_FIX_DISMISSED";

    // SHIP
    public const string ShipCardMinted = "SHIP_CARD_MINTED";

    // Repository access
    public const string RepoInviteFailed = "REPO_INVITE_FAILED";
    public const string RepoRevokeSkipped = "REPO_REVOKE_SKIPPED";
    public const string RepoCleanupFailed = "REPO_CLEANUP_FAILED";
    public const string RepoBranchCleanupFailed = "REPO_BRANCH_CLEANUP_FAILED";
}
