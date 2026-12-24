using ShipMate.Domain.Common;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Domain.Entities;

public enum ChecklistEditError
{
    None,
    ItemNotApplicable,
    MainJourneyRequired,
    ItemHasFeatures,
    TargetNotApplicable,
    FeaturesNotVerified,
    FeatureUnknown,
    NoteRequired
}

// Where the AI would list a feature, and why.
public record AiPlacement(Guid FeatureId, string ItemKey, string? Reason);

// Did this edit finish the list or reopen it? The service writes the audit record only on a change.
public enum ChecklistTransition { None, Completed, Reopened }

public record ChecklistEditResult(ChecklistEditError Error, ChecklistTransition Transition)
{
    public static ChecklistEditResult Fail(ChecklistEditError error) => new(error, ChecklistTransition.None);
}

/// <summary>
/// What the team checks on the running product before one version is shipped. Every MVP snapshot gets its own list,
/// so a version is never shipped on the strength of the previous one's checks.
///
/// The five checks are the ones the project is registered with. Each locked feature of the snapshot is listed under
/// one of them: a check that has features is done when they are all confirmed, a check without features is ticked
/// directly. Whether anything is done is never stored: it depends on the team and the code as they are now, so it is
/// worked out on every read by <see cref="Evaluate"/>.
/// </summary>
public class VerificationChecklist : BaseEntity
{
    public const int MinimumNoteLength = 10;
    public const int MaximumNoteLength = 500;
    public const int MaximumAiReasonLength = 500;

    public Guid WorkspaceId { get; set; }
    public Workspace Workspace { get; set; } = null!;

    public Guid MvpSnapshotId { get; set; }
    public MvpSnapshot MvpSnapshot { get; set; } = null!;

    // Copied from the snapshot: the version is the number the API and the UI speak in.
    public int SnapshotVersion { get; set; }

    public DateTime? UpdatedAt { get; private set; }

    // Raised by every edit; a save is accepted only if nobody edited since this was read.
    public int Revision { get; private set; }

    public List<VerificationChecklistItem> Items { get; set; } = new();
    public List<VerificationFeatureAssignment> Assignments { get; set; } = new();
    public List<VerificationFeatureConfirmation> Confirmations { get; set; } = new();

    // Only the foreign key is set, not the snapshot itself, so adding the list never touches the snapshot's own row.
    public static VerificationChecklist CreateFor(MvpSnapshot snapshot, VerificationChecklist? previous = null)
    {
        var checklist = new VerificationChecklist
        {
            WorkspaceId = snapshot.WorkspaceId,
            MvpSnapshotId = snapshot.Id,
            SnapshotVersion = snapshot.Version
        };

        foreach (var key in VerificationItemKeys.All)
        {
            checklist.Items.Add(new VerificationChecklistItem { ChecklistId = checklist.Id, ItemKey = key });
        }

        // Every locked feature starts under the main journey, so none is left unchecked if nobody sorts them.
        // A place chosen in the previous version, by the Manager or the AI, holds for this one too: a feature doesn't
        // move just because another one was added, and the AI is only asked about what is new.
        foreach (var feature in snapshot.Features.Where(f => f.Status == SnapshotFeatureStatus.Locked))
        {
            var chosen = previous?.Assignments.SingleOrDefault(
                a => a.FeatureId == feature.FeatureId && a.AssignedBy != VerificationAssignedBy.Default);

            checklist.Assignments.Add(new VerificationFeatureAssignment
            {
                ChecklistId = checklist.Id,
                FeatureId = feature.FeatureId,
                ItemKey = chosen?.ItemKey ?? VerificationItemKeys.MainUserJourney,
                AssignedBy = chosen?.AssignedBy ?? VerificationAssignedBy.Default,
                AiReason = chosen?.AiReason
            });
        }

        return checklist;
    }

    // A feature that became locked after the list was made (a claimed backup) goes under the main journey too.
    public VerificationFeatureAssignment? AddUnsorted(Guid featureId)
    {
        if (Assignments.Any(a => a.FeatureId == featureId))
        {
            return null;
        }

        var assignment = new VerificationFeatureAssignment
        {
            ChecklistId = Id,
            FeatureId = featureId,
            ItemKey = VerificationItemKeys.MainUserJourney,
            AssignedBy = VerificationAssignedBy.Default
        };

        // Same rule as moving a feature there: a tick made while the check had no features says nothing about this one.
        if (!HasFeatures(assignment.ItemKey))
        {
            ClearTick(Items.Single(i => i.ItemKey == assignment.ItemKey));
        }

        Assignments.Add(assignment);
        return assignment;
    }

    /// <summary>What the list is worth right now, in the order the checks are shown.</summary>
    public VerificationState Evaluate(VerificationContext context)
    {
        var shipped = context.ShippedVerificationAt is not null;
        var items = Items
            .OrderBy(i => OrderOf(i.ItemKey))
            .Select(item => EvaluateItem(item, context))
            .ToList();

        var missing = shipped ? [] : items.Where(i => !i.Done).Select(i => i.ItemKey).ToList();

        DateTime? completedAt = null;
        if (shipped)
        {
            completedAt = context.ShippedVerificationAt;
        }
        else if (missing.Count == 0)
        {
            // The list was finished when its last piece of evidence came in.
            var times = items.SelectMany(i => i.Features)
                .SelectMany(f => f.Confirmations)
                .Where(c => c.Counted)
                .Select(c => c.Confirmation.ConfirmedAt)
                .Concat(Items.Where(i => i.Applicable && i.Checked && i.CheckedAt is not null && !HasFeatures(i.ItemKey))
                    .Select(i => i.CheckedAt!.Value))
                .ToList();
            completedAt = times.Count > 0 ? times.Max() : null;
        }

        return new VerificationState(context.RequiredConfirmations, items, missing, completedAt);
    }

    /// <summary>
    /// Ticks or unticks a check that has no features. The key is known: the caller refuses anything else before
    /// getting here. No note sent keeps the old one; a blank note sent clears it.
    /// </summary>
    public ChecklistEditResult Check(
        string key, bool isChecked, string? note, Guid userId, DateTime now, VerificationContext context)
    {
        var item = ItemOf(key);

        if (isChecked && !item.Applicable)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.ItemNotApplicable);
        }

        if (isChecked && HasFeatures(key))
        {
            return ChecklistEditResult.Fail(ChecklistEditError.ItemHasFeatures);
        }

        var before = Evaluate(context);

        // Ticking an item whose tick still stands, for example to save a note, keeps who ticked it and when.
        var stands = item.Checked && TickGap(item, context) is null;
        if (isChecked && !stands)
        {
            // A check on the product as a whole means something only once its features have been tried.
            if (before.Items.SelectMany(i => i.Features).Any(f => !f.Done))
            {
                return ChecklistEditResult.Fail(ChecklistEditError.FeaturesNotVerified);
            }

            item.Checked = true;
            item.CheckedByUserId = userId;
            item.CheckedAt = now;
        }
        else if (!isChecked)
        {
            ClearTick(item);
        }

        if (note is not null)
        {
            item.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        }

        return Touch(before, context, now);
    }

    /// <summary>
    /// Marks a check as not fitting this product, or as fitting again. Either way it has to be ticked afresh:
    /// what was ticked under another rule says nothing now.
    /// </summary>
    public ChecklistEditResult SetApplicability(
        string key, bool applicable, string? reason, DateTime now, VerificationContext context)
    {
        // A product always has a main journey, so that check can't be skipped.
        if (!applicable && key == VerificationItemKeys.MainUserJourney)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.MainJourneyRequired);
        }

        // Skipping it would skip its features with it.
        if (!applicable && HasFeatures(key))
        {
            return ChecklistEditResult.Fail(ChecklistEditError.ItemHasFeatures);
        }

        var item = ItemOf(key);
        var before = Evaluate(context);

        // Saying again what is already so must not wipe a tick.
        if (item.Applicable == applicable)
        {
            if (!applicable)
            {
                item.NotApplicableReason = reason;
            }

            return Touch(before, context, now);
        }

        item.Applicable = applicable;
        item.NotApplicableReason = applicable ? null : reason;
        ClearTick(item);

        return Touch(before, context, now);
    }

    /// <summary>
    /// A member says the feature works as it is approved at <paramref name="approvedSha"/>. The caller has already
    /// made sure that commit is approved and is in the default branch. Saying it again replaces the member's own line.
    /// </summary>
    public ChecklistEditResult Confirm(
        Guid featureId, Guid userId, string? note, string approvedSha, DateTime now, VerificationContext context)
    {
        if (AssignmentOf(featureId) is null)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.FeatureUnknown);
        }

        var said = note?.Trim() ?? string.Empty;
        if (said.Length is < MinimumNoteLength or > MaximumNoteLength)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.NoteRequired);
        }

        var before = Evaluate(context);
        var own = ConfirmationOf(featureId, userId);
        if (own is null)
        {
            own = new VerificationFeatureConfirmation { ChecklistId = Id, FeatureId = featureId, UserId = userId };
            Confirmations.Add(own);
        }

        // Only a note changed about the same code keeps the time it was tried.
        if (!SameCommit(own.ApprovedSha, approvedSha))
        {
            own.ApprovedSha = approvedSha;
            own.ConfirmedAt = now;
        }

        own.Note = said;

        return Touch(before, context, now);
    }

    /// <summary>Takes back the member's own confirmation; nothing happens when they had none.</summary>
    public ChecklistEditResult Withdraw(Guid featureId, Guid userId, DateTime now, VerificationContext context)
    {
        if (AssignmentOf(featureId) is null)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.FeatureUnknown);
        }

        var own = ConfirmationOf(featureId, userId);
        if (own is null)
        {
            return new ChecklistEditResult(ChecklistEditError.None, ChecklistTransition.None);
        }

        var before = Evaluate(context);
        Confirmations.Remove(own);

        return Touch(before, context, now);
    }

    /// <summary>A Manager lists the feature under another check. What was confirmed about it stays: the code is the same.</summary>
    public ChecklistEditResult MoveFeature(Guid featureId, string itemKey, DateTime now, VerificationContext context)
    {
        var assignment = AssignmentOf(featureId);
        if (assignment is null)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.FeatureUnknown);
        }

        var target = ItemOf(itemKey);
        if (!target.Applicable)
        {
            return ChecklistEditResult.Fail(ChecklistEditError.TargetNotApplicable);
        }

        var before = Evaluate(context);

        Relist(assignment, target);
        assignment.AssignedBy = VerificationAssignedBy.Manager;
        assignment.AiReason = null;

        return Touch(before, context, now);
    }

    /// <summary>
    /// Sorts the features nobody has sorted yet. A feature the Manager placed stays where it is, and so does one sent
    /// to a check that doesn't exist or doesn't apply. False when nothing was taken.
    /// </summary>
    public bool PlaceByAi(IEnumerable<AiPlacement> placements, DateTime now)
    {
        var taken = false;
        foreach (var placement in placements)
        {
            var assignment = AssignmentOf(placement.FeatureId);
            var target = Items.SingleOrDefault(i => i.ItemKey == placement.ItemKey);
            if (assignment is not { AssignedBy: VerificationAssignedBy.Default } || target is not { Applicable: true })
            {
                continue;
            }

            Relist(assignment, target);
            assignment.AssignedBy = VerificationAssignedBy.Ai;
            var reason = placement.Reason?.Trim();
            assignment.AiReason = string.IsNullOrEmpty(reason)
                ? null
                : reason[..Math.Min(reason.Length, MaximumAiReasonLength)];
            taken = true;
        }

        if (taken)
        {
            UpdatedAt = now;
            Revision++;
        }

        return taken;
    }

    private void Relist(VerificationFeatureAssignment assignment, VerificationChecklistItem target)
    {
        if (assignment.ItemKey == target.ItemKey)
        {
            return;
        }

        // A direct tick was made while the check had no features; it says nothing about them.
        if (!HasFeatures(target.ItemKey))
        {
            ClearTick(target);
        }

        assignment.ItemKey = target.ItemKey;
    }

    private VerificationItemState EvaluateItem(VerificationChecklistItem item, VerificationContext context)
    {
        var shipped = context.ShippedVerificationAt is not null;

        var features = Assignments
            .Where(a => a.ItemKey == item.ItemKey)
            .Select(a => EvaluateFeature(a.FeatureId, context))
            .ToList();

        var tickGap = item.Checked && features.Count == 0 && !shipped ? TickGap(item, context) : null;

        var done = shipped
            || (features.Count > 0
                ? features.All(f => f.Done)
                : !item.Applicable || (item.Checked && tickGap is null));

        return new VerificationItemState(item.ItemKey, done, tickGap, features);
    }

    private VerificationFeatureState EvaluateFeature(Guid featureId, VerificationContext context)
    {
        var shipped = context.ShippedVerificationAt is not null;
        var approvedSha = context.Features.GetValueOrDefault(featureId)?.ApprovedSha;

        var confirmations = Confirmations
            .Where(c => c.FeatureId == featureId)
            .OrderBy(c => c.ConfirmedAt)
            .Select(c => new ConfirmationState(c, shipped
                ? null
                : MemberGap(c.UserId, context)
                    ?? (approvedSha is not null && SameCommit(c.ApprovedSha, approvedSha) ? null : VerificationGap.CodeChanged)))
            .ToList();

        // Enough people may have confirmed it, but someone says it doesn't work: it isn't verified until that is settled.
        var needsFix = context.NeedsFixFeatureIds?.Contains(featureId) == true;
        var done = shipped || (!needsFix && confirmations.Count(c => c.Counted) >= context.RequiredConfirmations);

        return new VerificationFeatureState(featureId, confirmations, done);
    }

    // A direct check is made on the whole product, so any feature approved after it puts it in doubt.
    private VerificationGap? TickGap(VerificationChecklistItem item, VerificationContext context)
    {
        if (item.CheckedByUserId is { } userId && MemberGap(userId, context) is { } gap)
        {
            return gap;
        }

        var changed = Assignments.Any(a =>
            context.Features.GetValueOrDefault(a.FeatureId)?.LastApprovedAt is { } approvedAt && approvedAt > item.CheckedAt);

        return changed ? VerificationGap.CodeChanged : null;
    }

    private static VerificationGap? MemberGap(Guid userId, VerificationContext context) =>
        !context.ActiveMemberIds.Contains(userId) ? VerificationGap.LeftWorkspace
        : !context.CountingMemberIds.Contains(userId) ? VerificationGap.AccountLocked
        : null;

    // Every accepted edit raises the revision and reports whether the list changed between done and not done.
    private ChecklistEditResult Touch(VerificationState before, VerificationContext context, DateTime now)
    {
        UpdatedAt = now;
        Revision++;

        var after = Evaluate(context);
        var transition = (before.Done, after.Done) switch
        {
            (false, true) => ChecklistTransition.Completed,
            (true, false) => ChecklistTransition.Reopened,
            _ => ChecklistTransition.None
        };

        return new ChecklistEditResult(ChecklistEditError.None, transition);
    }

    private static void ClearTick(VerificationChecklistItem item)
    {
        item.Checked = false;
        item.CheckedByUserId = null;
        item.CheckedAt = null;
    }

    private static bool SameCommit(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static int OrderOf(string key) => VerificationItemKeys.All.ToList().IndexOf(key);

    private bool HasFeatures(string key) => Assignments.Any(a => a.ItemKey == key);

    private VerificationChecklistItem ItemOf(string key) => Items.Single(i => i.ItemKey == key);

    private VerificationFeatureAssignment? AssignmentOf(Guid featureId) =>
        Assignments.SingleOrDefault(a => a.FeatureId == featureId);

    private VerificationFeatureConfirmation? ConfirmationOf(Guid featureId, Guid userId) =>
        Confirmations.SingleOrDefault(c => c.FeatureId == featureId && c.UserId == userId);
}
