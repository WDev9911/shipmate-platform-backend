using ShipMate.Application.DTOs.Verify;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Application.Services;

public class VerificationService : IVerificationService
{
    private readonly IWorkspaceAccessGuard _workspaceAccessGuard;
    private readonly IVerificationChecklistRepository _checklistRepository;
    private readonly IBuildSubmissionRepository _submissionRepository;
    private readonly IDriftAlertRepository _alertRepository;
    private readonly IAuditTrail _auditTrail;
    private readonly IWorkspaceMemberRepository _memberRepository;
    private readonly IShipCardRepository _shipCardRepository;
    private readonly IGitHubAppService _gitHubAppService;
    private readonly IVerificationNeedsFixRepository _needsFixRepository;
    private readonly IWorkspaceNotifier _notifier;

    public VerificationService(
        IWorkspaceAccessGuard workspaceAccessGuard,
        IVerificationChecklistRepository checklistRepository,
        IBuildSubmissionRepository submissionRepository,
        IDriftAlertRepository alertRepository,
        IAuditTrail auditTrail,
        IWorkspaceMemberRepository memberRepository,
        IShipCardRepository shipCardRepository,
        IGitHubAppService gitHubAppService,
        IVerificationNeedsFixRepository needsFixRepository,
        IWorkspaceNotifier notifier)
    {
        _workspaceAccessGuard = workspaceAccessGuard;
        _checklistRepository = checklistRepository;
        _submissionRepository = submissionRepository;
        _alertRepository = alertRepository;
        _auditTrail = auditTrail;
        _memberRepository = memberRepository;
        _shipCardRepository = shipCardRepository;
        _gitHubAppService = gitHubAppService;
        _needsFixRepository = needsFixRepository;
        _notifier = notifier;
    }

    // The team and the code as they are now, which decide what a list is worth. NeedsFix holds the reports about the
    // code approved now, dismissed ones included.
    private sealed record Situation(
        VerificationContext Context,
        IReadOnlyDictionary<Guid, BuildSubmissionStatus> NewestStatus,
        IReadOnlyDictionary<Guid, VerificationNeedsFix> NeedsFix);

    public async Task<List<VerificationChecklistSummaryDto>> GetAllAsync(Guid userId, Guid workspaceId)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var checklists = await _checklistRepository.GetByWorkspaceIdAsync(workspaceId);
        var situation = await ReadSituationAsync(workspaceId);
        var shippedAt = (await _shipCardRepository.GetByWorkspaceIdAsync(workspaceId))
            .ToDictionary(c => c.SnapshotVersion, c => (DateTime?)c.VerificationCompletedAt);

        return checklists.Select((c, index) =>
        {
            var state = c.Evaluate(
                situation.Context with { ShippedVerificationAt = shippedAt.GetValueOrDefault(c.SnapshotVersion) });

            return new VerificationChecklistSummaryDto
            {
                Version = c.SnapshotVersion,
                IsLatest = index == 0,
                AllItemsChecked = state.Done,
                MissingCount = state.MissingItems.Count,
                CompletedAt = state.CompletedAt
            };
        }).ToList();
    }

    public async Task<VerificationChecklistDto> GetAsync(Guid userId, Guid workspaceId, int version)
    {
        await _workspaceAccessGuard.GetWorkspaceAsMemberAsync(userId, workspaceId);

        var checklist = await GetChecklistOrThrow(workspaceId, version);
        var card = await _shipCardRepository.GetByVersionAsync(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId, card?.VerificationCompletedAt);

        return await ToDtoAsync(checklist, situation);
    }

    public async Task<VerificationChecklistDto> CheckItemAsync(
        Guid userId, Guid workspaceId, int version, string itemKey, CheckVerificationItemRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);
        RequireKnown(itemKey);

        var checklist = await GetWritableOrThrow(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId);

        var result = checklist.Check(itemKey, request.Checked, request.Note, userId, DateTime.UtcNow, situation.Context);
        ThrowIfRefused(result);

        return await SaveAsync(workspaceId, userId, checklist, situation, result);
    }

    public async Task<VerificationChecklistDto> SetApplicabilityAsync(
        Guid userId, Guid workspaceId, int version, string itemKey, SetVerificationItemApplicabilityRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);
        RequireKnown(itemKey);

        var checklist = await GetWritableOrThrow(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId);
        var wasApplicable = checklist.Items.Single(i => i.ItemKey == itemKey).Applicable;
        var reason = request.Reason?.Trim();

        var result = checklist.SetApplicability(itemKey, request.Applicable, reason, DateTime.UtcNow, situation.Context);
        ThrowIfRefused(result);

        // Skipping a check (or bringing it back) changes what "verified" means, so it leaves a record.
        // Saying again what is already so changes nothing and leaves none.
        if (wasApplicable != request.Applicable)
        {
            await _auditTrail.AppendAsync(workspaceId, AuditTypes.VerifyItemNotApplicable, userId, new
            {
                version = checklist.SnapshotVersion,
                itemKey,
                applicable = request.Applicable,
                reason = request.Applicable ? null : reason
            });
        }

        return await SaveAsync(workspaceId, userId, checklist, situation, result);
    }

    public async Task<VerificationChecklistDto> ConfirmFeatureAsync(
        Guid userId, Guid workspaceId, int version, Guid featureId, ConfirmVerificationFeatureRequest request)
    {
        var workspace = await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var checklist = await GetWritableOrThrow(workspaceId, version);
        if (checklist.Assignments.All(a => a.FeatureId != featureId))
        {
            throw new VerificationFeatureUnknownException();
        }

        var situation = await ReadSituationAsync(workspaceId);
        var approvedSha = situation.Context.Features.GetValueOrDefault(featureId)?.ApprovedSha
            ?? throw new VerificationFeatureNotApprovedException();

        if (situation.Context.NeedsFixFeatureIds?.Contains(featureId) == true)
        {
            throw new VerificationNeedsFixActiveException();
        }

        await EnsureInDefaultBranchAsync(workspace, approvedSha);

        var result = checklist.Confirm(featureId, userId, request.Note, approvedSha, DateTime.UtcNow, situation.Context);
        ThrowIfRefused(result);

        return await SaveAsync(workspaceId, userId, checklist, situation, result);
    }

    public async Task<VerificationChecklistDto> WithdrawFeatureAsync(
        Guid userId, Guid workspaceId, int version, Guid featureId)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var checklist = await GetWritableOrThrow(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId);

        var result = checklist.Withdraw(featureId, userId, DateTime.UtcNow, situation.Context);
        ThrowIfRefused(result);

        return await SaveAsync(workspaceId, userId, checklist, situation, result);
    }

    public async Task<VerificationChecklistDto> MoveFeatureAsync(
        Guid userId, Guid workspaceId, int version, Guid featureId, MoveVerificationFeatureRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);
        RequireKnown(request.ItemKey);

        var checklist = await GetWritableOrThrow(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId);

        var result = checklist.MoveFeature(featureId, request.ItemKey, DateTime.UtcNow, situation.Context);
        ThrowIfRefused(result);

        return await SaveAsync(workspaceId, userId, checklist, situation, result);
    }

    public async Task<VerificationReadiness> GetReadinessAsync(Guid workspaceId, int version)
    {
        // Read fresh: SHIP asks again right before minting a card, and must see anything taken back in the meantime.
        var checklist = await _checklistRepository.GetCurrentByVersionAsync(workspaceId, version);
        if (checklist is null)
        {
            return VerificationReadiness.Missing;
        }

        var card = await _shipCardRepository.GetByVersionAsync(workspaceId, version);
        var situation = await ReadSituationAsync(workspaceId, card?.VerificationCompletedAt);
        var state = checklist.Evaluate(situation.Context);

        return new VerificationReadiness(
            Exists: true,
            state.Done,
            state.MissingItems,
            state.CompletedAt,
            checklist.Id,
            // The confirmations that count: the ones the list was completed with.
            state.Items.SelectMany(i => i.Features).SelectMany(f => f.Confirmations).Count(c => c.Counted));
    }

    private async Task<Situation> ReadSituationAsync(Guid workspaceId, DateTime? shippedVerificationAt = null)
    {
        var active = (await _memberRepository.GetCurrentByWorkspaceIdAsync(workspaceId))
            .Where(m => m.Status == WorkspaceMemberStatus.Active)
            .ToList();

        var newest = (await _submissionRepository.GetLatestPerFeatureAsync(workspaceId))
            .ToDictionary(s => s.FeatureId);
        var approvals = (await _submissionRepository.GetLatestApprovalPerFeatureAsync(workspaceId))
            .ToDictionary(a => a.FeatureId, a => a.ApprovedAt);

        var facts = newest.Keys.Union(approvals.Keys).ToDictionary(
            featureId => featureId,
            featureId =>
            {
                // "Approved" means what it means for SHIP: the newest submission was approved.
                var submission = newest.GetValueOrDefault(featureId);
                var approved = submission?.Status == BuildSubmissionStatus.Approved ? submission : null;

                return new FeatureBuildFact(
                    approved?.ApprovedSha,
                    approved?.SubmittedByUserId,
                    approvals.TryGetValue(featureId, out var at) ? at : null);
            });

        // A report about older code says nothing about the code approved now: as if there were none.
        var needsFix = (await _needsFixRepository.GetByWorkspaceIdAsync(workspaceId))
            .Where(n => n.IsAbout(facts.GetValueOrDefault(n.FeatureId)?.ApprovedSha))
            .ToDictionary(n => n.FeatureId);

        var context = new VerificationContext(
            active.Select(m => m.UserId).ToHashSet(),
            active.Where(m => m.User is { Status: UserStatus.Active }).Select(m => m.UserId).ToHashSet(),
            facts,
            shippedVerificationAt,
            needsFix.Values.Where(n => n.DismissedAt is null).Select(n => n.FeatureId).ToHashSet());

        return new Situation(context, newest.ToDictionary(p => p.Key, p => p.Value.Status), needsFix);
    }

    // Approval only moves the feature branch. What runs in production is built from the default branch, so a feature
    // can be tried there once its commit is in it, or once a pull request carrying it was merged into it (a squash or
    // rebase merge leaves other commits behind than the approved one).
    private async Task EnsureInDefaultBranchAsync(Workspace workspace, string approvedSha)
    {
        if (string.IsNullOrEmpty(workspace.GitHubRepoOwner) || string.IsNullOrEmpty(workspace.GitHubRepoName)
            || workspace.GitHubInstallationId is not { } installationId)
        {
            throw new WorkspaceRepoNotLinkedException();
        }

        if (workspace.GovernanceSuspendedAt is not null)
        {
            throw new GovernanceSuspendedException();
        }

        var owner = workspace.GitHubRepoOwner;
        var repo = workspace.GitHubRepoName;
        var defaultBranch = await _gitHubAppService.GetDefaultBranchAsync(installationId, owner, repo);

        // What the commit has that the default branch doesn't; nothing means it is already in there.
        var ahead = await _gitHubAppService.CompareAsync(installationId, owner, repo, defaultBranch, approvedSha)
            ?? throw new VerificationFeatureNotMergedException();
        if (ahead is { Truncated: false, CommitMessages.Count: 0 })
        {
            return;
        }

        var pulls = await _gitHubAppService.GetMergedPullRequestsOfCommitAsync(installationId, owner, repo, approvedSha);
        if (pulls.All(p => p.BaseRef != defaultBranch))
        {
            throw new VerificationFeatureNotMergedException();
        }
    }

    // ---- "not working" reports ----

    public async Task<NeedsFixDto> ReportNeedsFixAsync(
        Guid userId, Guid workspaceId, Guid featureId, ReportNeedsFixRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var checklist = await GetLatestWritableOrThrow(workspaceId, featureId);
        var situation = await ReadSituationAsync(workspaceId);
        var approvedSha = situation.Context.Features.GetValueOrDefault(featureId)?.ApprovedSha
            ?? throw new VerificationFeatureNotApprovedException();

        // The feature's earlier report, about any code: a new one takes its place unless it still holds.
        var report = (await _needsFixRepository.GetByWorkspaceIdAsync(workspaceId)).SingleOrDefault(n => n.FeatureId == featureId);
        if (report?.IsActiveFor(approvedSha) == true)
        {
            throw new VerificationNeedsFixActiveException();
        }

        var note = request.Note.Trim();
        if (report is null)
        {
            report = new VerificationNeedsFix { WorkspaceId = workspaceId, FeatureId = featureId };
            await _needsFixRepository.AddAsync(report);
        }

        report.Report(userId, note, approvedSha, DateTime.UtcNow);

        await _auditTrail.AppendAsync(workspaceId, AuditTypes.NeedsFixReported, userId, new
        {
            version = checklist.SnapshotVersion,
            featureId,
            approvedSha,
            note
        });

        await _needsFixRepository.SaveChangesAsync();
        await NotifyNeedsFixAsync(workspaceId, featureId);

        return ToDto(report)!;
    }

    public async Task WithdrawNeedsFixAsync(Guid userId, Guid workspaceId, Guid featureId)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsMemberAsync(userId, workspaceId);

        var checklist = await GetLatestWritableOrThrow(workspaceId, featureId);
        var situation = await ReadSituationAsync(workspaceId);
        var report = ActiveReportOrThrow(situation, featureId);
        if (report.ReportedByUserId != userId)
        {
            throw new VerificationNeedsFixNotReporterException();
        }

        _needsFixRepository.Remove(report);
        await _auditTrail.AppendAsync(workspaceId, AuditTypes.NeedsFixWithdrawn, userId, new
        {
            version = checklist.SnapshotVersion,
            featureId,
            approvedSha = report.ApprovedSha
        });

        await AppendIfSettlingCompletesAsync(workspaceId, userId, checklist, situation.Context, featureId);
        await _needsFixRepository.SaveChangesAsync();
        await NotifyNeedsFixAsync(workspaceId, featureId);
    }

    public async Task<NeedsFixDto> DismissNeedsFixAsync(
        Guid userId, Guid workspaceId, Guid featureId, DismissNeedsFixRequest request)
    {
        await _workspaceAccessGuard.GetWritableWorkspaceAsManagerAsync(userId, workspaceId);

        var checklist = await GetLatestWritableOrThrow(workspaceId, featureId);
        var situation = await ReadSituationAsync(workspaceId);
        var report = ActiveReportOrThrow(situation, featureId);

        // A Manager setting aside a report about code they wrote themselves: the record and the report say so.
        var bySelf = situation.Context.Features.GetValueOrDefault(featureId)?.AuthorUserId == userId;
        var reason = request.Reason.Trim();
        report.Dismiss(userId, reason, bySelf, DateTime.UtcNow);

        await _auditTrail.AppendAsync(workspaceId, AuditTypes.NeedsFixDismissed, userId, new
        {
            version = checklist.SnapshotVersion,
            featureId,
            approvedSha = report.ApprovedSha,
            reportedByUserId = report.ReportedByUserId,
            reason,
            dismissedBySelf = bySelf
        });

        await AppendIfSettlingCompletesAsync(workspaceId, userId, checklist, situation.Context, featureId);
        await _needsFixRepository.SaveChangesAsync();
        await NotifyNeedsFixAsync(workspaceId, featureId);

        return ToDto(report)!;
    }

    // Reports are made on what the team is verifying now: the newest version, until it ships.
    private async Task<VerificationChecklist> GetLatestWritableOrThrow(Guid workspaceId, Guid featureId)
    {
        var latest = await _checklistRepository.GetLatestVersionAsync(workspaceId);
        if (latest == 0)
        {
            throw new NotFoundException("Verification checklist", workspaceId);
        }

        var checklist = await GetWritableOrThrow(workspaceId, latest);
        if (checklist.Assignments.All(a => a.FeatureId != featureId))
        {
            throw new VerificationFeatureUnknownException();
        }

        return checklist;
    }

    private static VerificationNeedsFix ActiveReportOrThrow(Situation situation, Guid featureId) =>
        situation.NeedsFix.GetValueOrDefault(featureId) is { DismissedAt: null } report
            ? report
            : throw new NotFoundException("Needs-fix report", featureId);

    // Settling the last open report can finish the list without anyone ticking anything: it is recorded as when a tick
    // finishes it.
    private async Task AppendIfSettlingCompletesAsync(
        Guid workspaceId, Guid userId, VerificationChecklist checklist, VerificationContext context, Guid featureId)
    {
        var settled = context with
        {
            NeedsFixFeatureIds = (context.NeedsFixFeatureIds ?? new HashSet<Guid>()).Where(id => id != featureId).ToHashSet()
        };

        if (!checklist.Evaluate(context).Done && checklist.Evaluate(settled).Done)
        {
            await AppendCompletedAsync(workspaceId, userId, checklist, settled);
        }
    }

    private Task NotifyNeedsFixAsync(Guid workspaceId, Guid featureId) =>
        _notifier.PublishAsync(workspaceId, WorkspaceEvents.VerificationNeedsFixUpdated, new { featureId });

    private static NeedsFixDto? ToDto(VerificationNeedsFix? report) => report is null
        ? null
        : new NeedsFixDto
        {
            ReportedByUserId = report.ReportedByUserId,
            Note = report.Note,
            ReportedAt = report.ReportedAt,
            ApprovedSha = report.ApprovedSha,
            DismissedByUserId = report.DismissedByUserId,
            DismissedReason = report.DismissedReason,
            DismissedBySelf = report.DismissedBySelf
        };

    private async Task<VerificationChecklist> GetChecklistOrThrow(Guid workspaceId, int version) =>
        await _checklistRepository.GetByVersionAsync(workspaceId, version)
            ?? throw new NotFoundException("Verification checklist", version);

    // A shipped version is history, and an older one was replaced: neither takes new ticks.
    private async Task<VerificationChecklist> GetWritableOrThrow(Guid workspaceId, int version)
    {
        var checklist = await GetChecklistOrThrow(workspaceId, version);

        if (await _shipCardRepository.ExistsAsync(workspaceId, version))
        {
            throw new VerificationVersionShippedException();
        }

        if (await _checklistRepository.GetLatestVersionAsync(workspaceId) > version)
        {
            throw new VerificationVersionNotLatestException();
        }

        return checklist;
    }

    private static void RequireKnown(string itemKey)
    {
        if (!VerificationItemKeys.IsKnown(itemKey))
        {
            throw new VerificationItemUnknownException();
        }
    }

    private static void ThrowIfRefused(ChecklistEditResult result)
    {
        switch (result.Error)
        {
            case ChecklistEditError.ItemNotApplicable:
                throw new VerificationItemNotApplicableException();
            case ChecklistEditError.MainJourneyRequired:
                throw new VerificationMainJourneyRequiredException();
            case ChecklistEditError.ItemHasFeatures:
                throw new VerificationItemHasFeaturesException();
            case ChecklistEditError.TargetNotApplicable:
                throw new VerificationTargetNotApplicableException();
            case ChecklistEditError.FeaturesNotVerified:
                throw new VerificationFeaturesNotVerifiedException();
            case ChecklistEditError.FeatureUnknown:
                throw new VerificationFeatureUnknownException();
            case ChecklistEditError.NoteRequired:
                throw new VerificationNoteRequiredException();
        }
    }

    // The list and its audit records are saved in one go.
    private async Task<VerificationChecklistDto> SaveAsync(
        Guid workspaceId, Guid userId, VerificationChecklist checklist, Situation situation, ChecklistEditResult result)
    {
        if (result.Transition == ChecklistTransition.Completed)
        {
            await AppendCompletedAsync(workspaceId, userId, checklist, situation.Context);
        }

        await _checklistRepository.SaveChangesAsync();

        return await ToDtoAsync(checklist, situation);
    }

    // The record keeps what the team tried, ticked and skipped, so the finished list can be read back later.
    private async Task AppendCompletedAsync(
        Guid workspaceId, Guid userId, VerificationChecklist checklist, VerificationContext context)
    {
        var state = checklist.Evaluate(context);

        await _auditTrail.AppendAsync(workspaceId, AuditTypes.VerifyCompleted, userId, new
        {
            version = checklist.SnapshotVersion,
            checklistId = checklist.Id,
            items = checklist.Items
                .OrderBy(i => VerificationItemKeys.All.ToList().IndexOf(i.ItemKey))
                .Select(i => new { key = i.ItemKey, applicable = i.Applicable, @checked = i.Checked }),
            features = state.Items.SelectMany(item => item.Features.Select(f => new
            {
                featureId = f.FeatureId,
                itemKey = item.ItemKey,
                confirmations = f.Confirmations.Where(c => c.Counted).Select(c => new
                {
                    userId = c.Confirmation.UserId,
                    kind = KindOf(c.Confirmation, context),
                    sha = c.Confirmation.ApprovedSha
                })
            }))
        });
    }

    private async Task<VerificationChecklistDto> ToDtoAsync(VerificationChecklist checklist, Situation situation)
    {
        var context = situation.Context;
        var state = checklist.Evaluate(context);
        var shipped = context.ShippedVerificationAt is not null;
        var lockedFeatures = checklist.MvpSnapshot.Features
            .Where(f => f.Status == SnapshotFeatureStatus.Locked)
            .ToList();
        var byId = lockedFeatures.ToDictionary(f => f.FeatureId);

        return new VerificationChecklistDto
        {
            Version = checklist.SnapshotVersion,
            AllItemsChecked = state.Done,
            CompletedAt = state.CompletedAt,
            MissingItems = state.MissingItems.ToList(),
            RequiredConfirmations = state.RequiredConfirmations,
            SoloWorkspace = context.CountingMemberIds.Count == 1,
            Shipped = shipped,
            Writable = !shipped
                && await _checklistRepository.GetLatestVersionAsync(checklist.WorkspaceId) <= checklist.SnapshotVersion,
            Items = state.Items.Select(s => ToItemDto(checklist, s, byId, situation)).ToList(),
            Info = await InfoAsync(checklist.WorkspaceId, lockedFeatures, situation)
        };
    }

    private static VerificationItemDto ToItemDto(
        VerificationChecklist checklist, VerificationItemState state,
        IReadOnlyDictionary<Guid, SnapshotFeature> features, Situation situation)
    {
        var item = checklist.Items.Single(i => i.ItemKey == state.ItemKey);

        return new VerificationItemDto
        {
            Key = item.ItemKey,
            Applicable = item.Applicable,
            NotApplicableReason = item.NotApplicableReason,
            Checked = item.Checked,
            Note = item.Note,
            CheckedByUserId = item.CheckedByUserId,
            CheckedAt = item.CheckedAt,
            Done = state.Done,
            Stale = state.TickGap is not null,
            NotCountedReason = NameOf(state.TickGap),
            Features = state.Features
                .Where(f => features.ContainsKey(f.FeatureId))
                .OrderBy(f => features[f.FeatureId].Name)
                .Select(f => ToFeatureDto(checklist, f, features[f.FeatureId], situation))
                .ToList()
        };
    }

    private static VerificationFeatureDto ToFeatureDto(
        VerificationChecklist checklist, VerificationFeatureState state, SnapshotFeature feature, Situation situation)
    {
        var assignment = checklist.Assignments.Single(a => a.FeatureId == state.FeatureId);

        return new VerificationFeatureDto
        {
            FeatureId = state.FeatureId,
            Name = feature.Name,
            Layer = feature.Layer,
            Description = feature.Description,
            AcceptanceCriteria = feature.AcceptanceCriteria,
            BuildStatus = !situation.NewestStatus.TryGetValue(state.FeatureId, out var status) ? "not_submitted"
                : status == BuildSubmissionStatus.Approved ? "approved" : "in_progress",
            AuthorUserId = situation.Context.Features.GetValueOrDefault(state.FeatureId)?.AuthorUserId,
            AssignedBy = assignment.AssignedBy.ToString().ToLowerInvariant(),
            AiReason = assignment.AiReason,
            Done = state.Done,
            // A shipped list is history: what is said about the code now doesn't belong on it.
            NeedsFix = situation.Context.ShippedVerificationAt is null
                ? ToDto(situation.NeedsFix.GetValueOrDefault(state.FeatureId))
                : null,
            Confirmations = state.Confirmations.Select(c => new VerificationConfirmationDto
            {
                UserId = c.Confirmation.UserId,
                Note = c.Confirmation.Note,
                ConfirmedAt = c.Confirmation.ConfirmedAt,
                Kind = KindOf(c.Confirmation, situation.Context),
                Counted = c.Counted,
                NotCountedReason = NameOf(c.Gap)
            }).ToList()
        };
    }

    // Whether the member who confirmed is the one who wrote the approved code.
    private static string? KindOf(VerificationFeatureConfirmation confirmation, VerificationContext context) =>
        context.Features.GetValueOrDefault(confirmation.FeatureId)?.AuthorUserId is { } author
            ? author == confirmation.UserId ? "self" : "cross"
            : null;

    private static string? NameOf(VerificationGap? gap) => gap switch
    {
        VerificationGap.CodeChanged => "code_changed",
        VerificationGap.LeftWorkspace => "left_workspace",
        VerificationGap.AccountLocked => "account_locked",
        _ => null
    };

    // An alert counts while its feature is still locked in this version, whichever version raised it:
    // an alert from v1 that nobody dealt with is still open when v2 comes.
    private async Task<VerificationInfoDto> InfoAsync(
        Guid workspaceId, List<SnapshotFeature> lockedFeatures, Situation situation)
    {
        var lockedIds = lockedFeatures.Select(f => f.FeatureId).ToHashSet();
        var openDrift = (await _alertRepository.GetOpenByWorkspaceAsync(workspaceId))
            .Count(a => lockedIds.Contains(a.FeatureId));

        return new VerificationInfoDto
        {
            OpenDriftCount = openDrift,
            ApprovedFeatures = lockedIds.Count(id =>
                situation.NewestStatus.TryGetValue(id, out var status) && status == BuildSubmissionStatus.Approved),
            LockedFeatures = lockedFeatures.Count
        };
    }
}
