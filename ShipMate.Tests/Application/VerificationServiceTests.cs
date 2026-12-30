using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ShipMate.Application.DTOs.Verify;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Tests.Application;

public class VerificationServiceTests
{
    private readonly IWorkspaceAccessGuard _guard = TestGuard.Create();
    private readonly IVerificationChecklistRepository _checklists = Substitute.For<IVerificationChecklistRepository>();
    private readonly IBuildSubmissionRepository _submissions = Substitute.For<IBuildSubmissionRepository>();
    private readonly IDriftAlertRepository _alerts = Substitute.For<IDriftAlertRepository>();
    private readonly InMemoryAuditTrailRepository _auditEntries = new();
    private readonly IWorkspaceMemberRepository _members = Substitute.For<IWorkspaceMemberRepository>();
    private readonly IShipCardRepository _cards = Substitute.For<IShipCardRepository>();
    private readonly IGitHubAppService _github = Substitute.For<IGitHubAppService>();
    private readonly IVerificationNeedsFixRepository _needsFix = Substitute.For<IVerificationNeedsFixRepository>();
    private readonly List<VerificationNeedsFix> _reports = new();
    private readonly IWorkspaceNotifier _notifier = Substitute.For<IWorkspaceNotifier>();
    private readonly Dictionary<Guid, BuildSubmission> _newest = new();
    private readonly Dictionary<Guid, ApprovedSubmissionInfo> _approvals = new();
    private readonly VerificationService _service;

    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly Guid _manager = Guid.NewGuid();
    private readonly Guid _developer = Guid.NewGuid();
    private readonly SnapshotFeature _a = Feature("a");
    private readonly SnapshotFeature _b = Feature("b");
    private readonly SnapshotFeature _replaced = Feature("replaced", SnapshotFeatureStatus.Replaced);
    private readonly SnapshotFeature _backup = Feature("backup", SnapshotFeatureStatus.Backup);
    private readonly MvpSnapshot _snapshot;
    private VerificationChecklist _checklist;
    private readonly List<DriftAlert> _openAlerts = new();

    public VerificationServiceTests()
    {
        _service = new VerificationService(
            _guard, _checklists, _submissions, _alerts, new AuditTrail(_auditEntries), _members, _cards, _github, _needsFix, _notifier);
        _needsFix.GetByWorkspaceIdAsync(_workspaceId).Returns(_ => _reports.ToList());
        _needsFix.When(r => r.AddAsync(Arg.Any<VerificationNeedsFix>())).Do(c => _reports.Add(c.Arg<VerificationNeedsFix>()));
        _needsFix.When(r => r.Remove(Arg.Any<VerificationNeedsFix>())).Do(c => _reports.Remove(c.Arg<VerificationNeedsFix>()));

        GivenTeam(_manager, _developer);
        _submissions.GetLatestPerFeatureAsync(_workspaceId).Returns(_ => _newest.Values.ToList());
        _submissions.GetLatestApprovalPerFeatureAsync(_workspaceId).Returns(_ => _approvals.Values.ToList());
        _cards.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<ShipCard>());

        _snapshot = new MvpSnapshot { WorkspaceId = _workspaceId, Version = 2 };
        foreach (var feature in new[] { _a, _b, _replaced, _backup })
        {
            _snapshot.Features.Add(feature);
        }

        _checklist = VerificationChecklist.CreateFor(new MvpSnapshot { Id = _snapshot.Id, WorkspaceId = _workspaceId, Version = 2 });
        _checklist.MvpSnapshot = _snapshot;

        _checklists.GetByVersionAsync(_workspaceId, 2).Returns(_checklist);
        _checklists.GetCurrentByVersionAsync(_workspaceId, 2).Returns(_checklist);
        _alerts.GetOpenByWorkspaceAsync(_workspaceId).Returns(_openAlerts);
        _guard.GetWorkspaceAsManagerAsync(_developer, _workspaceId).ThrowsAsync(new WorkspacePermissionDeniedException());
    }

    private static SnapshotFeature Feature(string name, SnapshotFeatureStatus status = SnapshotFeatureStatus.Locked) =>
        new() { FeatureId = Guid.NewGuid(), Name = name, Complexity = 2, Status = status };

    private void NewestSubmissionOf(SnapshotFeature feature, BuildSubmissionStatus status) =>
        _newest[feature.FeatureId] =
            new BuildSubmission { WorkspaceId = _workspaceId, FeatureId = feature.FeatureId, Status = status };

    // Written by the developer and approved; yesterday unless a test says when.
    private void Approved(SnapshotFeature feature, string sha = "sha1", DateTime? at = null)
    {
        var approvedAt = at ?? DateTime.UtcNow.AddDays(-1);
        _newest[feature.FeatureId] = new BuildSubmission
        {
            WorkspaceId = _workspaceId, FeatureId = feature.FeatureId, SubmittedByUserId = _developer,
            Status = BuildSubmissionStatus.Approved, ApprovedSha = sha, ApprovedAt = approvedAt
        };
        _approvals[feature.FeatureId] = new ApprovedSubmissionInfo(
            feature.FeatureId, _newest[feature.FeatureId].Id, approvedAt, _manager, "Manager", sha);
    }

    private WorkspaceMember Member(Guid userId, UserStatus account = UserStatus.Active) =>
        new() { WorkspaceId = _workspaceId, UserId = userId, User = new User { Id = userId, Status = account } };

    private void GivenMembers(params WorkspaceMember[] members) =>
        _members.GetCurrentByWorkspaceIdAsync(_workspaceId).Returns(members.ToList());

    private void GivenTeam(params Guid[] userIds) => GivenMembers(userIds.Select(id => Member(id)).ToArray());

    private VerificationContext TeamContext() =>
        new(new HashSet<Guid> { _manager, _developer }, new HashSet<Guid> { _manager, _developer },
            new Dictionary<Guid, FeatureBuildFact>());

    private void OpenDriftOn(SnapshotFeature feature, int raisedInVersion = 2) =>
        _openAlerts.Add(new DriftAlert { WorkspaceId = _workspaceId, FeatureId = feature.FeatureId, SnapshotVersionAtCheck = raisedInVersion });

    private async Task TickEverythingExcept(string leftOut)
    {
        foreach (var key in VerificationItemKeys.All.Where(k => k != leftOut))
        {
            await _service.CheckItemAsync(_manager, _workspaceId, 2, key, new CheckVerificationItemRequest { Checked = true });
        }
    }

    private List<AuditTrailEntry> Records(string type) => _auditEntries.Entries.Where(e => e.AuditType == type).ToList();

    // ---- reading ----

    [Fact]
    public async Task GetAll_ListsNewestFirst_AndFlagsTheLatest()
    {
        var older = VerificationChecklist.CreateFor(new MvpSnapshot { WorkspaceId = _workspaceId, Version = 1 });
        older.Check(VerificationItemKeys.MainUserJourney, true, null, _manager, DateTime.UtcNow, TeamContext());
        _checklists.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<VerificationChecklist> { _checklist, older });

        var result = await _service.GetAllAsync(_manager, _workspaceId);

        Assert.Equal([2, 1], result.Select(c => c.Version));
        Assert.True(result[0].IsLatest);
        Assert.False(result[1].IsLatest);
        Assert.Equal(5, result[0].MissingCount);
        Assert.Equal(4, result[1].MissingCount);
    }

    [Fact]
    public async Task Get_UnknownVersion_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _service.GetAsync(_manager, _workspaceId, 9));
    }

    [Fact]
    public async Task Get_ShowsEveryItemInTheFixedOrder_AndWhatIsMissing()
    {
        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        Assert.Equal(2, result.Version);
        Assert.False(result.AllItemsChecked);
        Assert.Equal(VerificationItemKeys.All, result.Items.Select(i => i.Key));
        Assert.Equal(VerificationItemKeys.All, result.MissingItems);
    }

    [Fact]
    public async Task Get_ShowsOpenDriftAndFeatureProgress_WithoutBlocking()
    {
        NewestSubmissionOf(_a, BuildSubmissionStatus.Approved);
        NewestSubmissionOf(_b, BuildSubmissionStatus.Drift);
        OpenDriftOn(_b);

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        Assert.Equal(1, result.Info.OpenDriftCount);
        Assert.Equal(1, result.Info.ApprovedFeatures);
        Assert.Equal(2, result.Info.LockedFeatures);
        Assert.False(result.AllItemsChecked);
    }

    [Fact]
    public async Task Get_CountsADriftRaisedInAnEarlierVersion_WhenItsFeatureIsStillLocked()
    {
        OpenDriftOn(_a, raisedInVersion: 1);

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        Assert.Equal(1, result.Info.OpenDriftCount);
    }

    [Fact]
    public async Task Get_DoesNotCountADriftOnAReplacedOrBackupFeature()
    {
        OpenDriftOn(_replaced, raisedInVersion: 1);
        OpenDriftOn(_backup);

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        Assert.Equal(0, result.Info.OpenDriftCount);
    }

    // ---- ticking ----

    [Fact]
    public async Task CheckItem_ByAMember_RecordsWhoAndWhen()
    {
        var result = await _service.CheckItemAsync(_developer, _workspaceId, 2, VerificationItemKeys.BasicCrud,
            new CheckVerificationItemRequest { Checked = true, Note = "Checked on the live site" });

        var item = result.Items.Single(i => i.Key == VerificationItemKeys.BasicCrud);
        Assert.True(item.Checked);
        Assert.Equal(_developer, item.CheckedByUserId);
        Assert.NotNull(item.CheckedAt);
        Assert.Equal("Checked on the live site", item.Note);
        await _checklists.Received(1).SaveChangesAsync();
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.VerificationUpdated, Arg.Any<object>());
    }

    [Fact]
    public async Task CheckItem_UnknownKey_IsBadRequest()
    {
        var ex = await Assert.ThrowsAsync<VerificationItemUnknownException>(() => _service.CheckItemAsync(
            _developer, _workspaceId, 2, "deploys_on_friday", new CheckVerificationItemRequest { Checked = true }));

        Assert.Equal(400, ex.StatusCode);
        await _checklists.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task CheckItem_UnknownVersion_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _service.CheckItemAsync(
            _developer, _workspaceId, 9, VerificationItemKeys.BasicCrud, new CheckVerificationItemRequest { Checked = true }));
    }

    [Fact]
    public async Task CheckItem_ANotApplicableItem_IsConflict()
    {
        await _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.Authentication,
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "The product has no accounts" });

        await Assert.ThrowsAsync<VerificationItemNotApplicableException>(() => _service.CheckItemAsync(
            _developer, _workspaceId, 2, VerificationItemKeys.Authentication, new CheckVerificationItemRequest { Checked = true }));
    }

    [Fact]
    public async Task CheckItem_CompletingTheList_AppendsVerifyCompleted()
    {
        await TickEverythingExcept(VerificationItemKeys.BasicCrud);
        Assert.Empty(Records(AuditTypes.VerifyCompleted));

        var result = await _service.CheckItemAsync(_developer, _workspaceId, 2, VerificationItemKeys.BasicCrud,
            new CheckVerificationItemRequest { Checked = true });

        Assert.True(result.AllItemsChecked);
        Assert.NotNull(result.CompletedAt);
        var record = Assert.Single(Records(AuditTypes.VerifyCompleted));
        Assert.Equal(_developer, record.ActorUserId);
        Assert.Contains("\"version\":2", record.Payload);
    }

    [Fact]
    public async Task CheckItem_NotCompleting_AppendsNothing()
    {
        await _service.CheckItemAsync(_developer, _workspaceId, 2, VerificationItemKeys.BasicCrud,
            new CheckVerificationItemRequest { Checked = true });

        Assert.Empty(_auditEntries.Entries);
    }

    [Fact]
    public async Task CheckItem_UntickingAfterCompletion_ReopensWithoutANewRecord()
    {
        await TickEverythingExcept("none");
        Assert.Single(Records(AuditTypes.VerifyCompleted));

        var result = await _service.CheckItemAsync(_developer, _workspaceId, 2, VerificationItemKeys.BasicCrud,
            new CheckVerificationItemRequest { Checked = false });

        Assert.False(result.AllItemsChecked);
        Assert.Null(result.CompletedAt);
        Assert.Single(Records(AuditTypes.VerifyCompleted));
    }

    // ---- skipping a check ----

    [Fact]
    public async Task SetApplicability_ByADeveloper_IsDenied()
    {
        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() => _service.SetApplicabilityAsync(
            _developer, _workspaceId, 2, VerificationItemKeys.Authentication,
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "The product has no accounts" }));

        Assert.True(_checklist.Items.Single(i => i.ItemKey == VerificationItemKeys.Authentication).Applicable);
    }

    [Fact]
    public async Task SetApplicability_ByTheManager_AppendsItsRecordWithTheReason()
    {
        var result = await _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.Authentication,
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "  The product has no accounts  " });

        var item = result.Items.Single(i => i.Key == VerificationItemKeys.Authentication);
        Assert.False(item.Applicable);
        Assert.Equal("The product has no accounts", item.NotApplicableReason);

        var record = Assert.Single(Records(AuditTypes.VerifyItemNotApplicable));
        Assert.Equal(_manager, record.ActorUserId);
        Assert.Contains("authentication", record.Payload);
        Assert.Contains("The product has no accounts", record.Payload);
    }

    [Fact]
    public async Task SetApplicability_SayingAgainWhatIsAlreadySo_AppendsNothing()
    {
        await _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.Authentication,
            new SetVerificationItemApplicabilityRequest { Applicable = true });

        Assert.Empty(_auditEntries.Entries);
    }

    [Fact]
    public async Task SetApplicability_ThatCompletesTheList_AppendsBothRecords()
    {
        await TickEverythingExcept(VerificationItemKeys.Authentication);

        var result = await _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.Authentication,
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "The product has no accounts" });

        Assert.True(result.AllItemsChecked);
        Assert.Single(Records(AuditTypes.VerifyItemNotApplicable));
        Assert.Single(Records(AuditTypes.VerifyCompleted));
    }

    [Fact]
    public async Task SetApplicability_MainUserJourney_IsConflict()
    {
        var ex = await Assert.ThrowsAsync<VerificationMainJourneyRequiredException>(() => _service.SetApplicabilityAsync(
            _manager, _workspaceId, 2, VerificationItemKeys.MainUserJourney,
            new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "Not for this product" }));

        Assert.Equal(409, ex.StatusCode);
        Assert.Empty(_auditEntries.Entries);
    }

    [Fact]
    public async Task SetApplicability_UnknownKey_IsBadRequest()
    {
        await Assert.ThrowsAsync<VerificationItemUnknownException>(() => _service.SetApplicabilityAsync(
            _manager, _workspaceId, 2, "nope", new SetVerificationItemApplicabilityRequest { Applicable = true }));
    }

    // ---- features: the list of a version that locked a and b ----

    private const string Tried = "Tried it on the live site";

    private Workspace GivenFeatureList()
    {
        _checklist = VerificationChecklist.CreateFor(_snapshot);
        _checklist.MvpSnapshot = _snapshot;
        _checklists.GetByVersionAsync(_workspaceId, 2).Returns(_checklist);
        _checklists.GetCurrentByVersionAsync(_workspaceId, 2).Returns(_checklist);

        var workspace = new Workspace
        {
            Id = _workspaceId, GitHubRepoOwner = "org", GitHubRepoName = "repo", GitHubInstallationId = 7
        };
        _guard.GetWorkspaceAsMemberAsync(Arg.Any<Guid>(), _workspaceId).Returns(workspace);
        _github.GetDefaultBranchAsync(7, "org", "repo").Returns("main");
        GivenAhead();
        return workspace;
    }

    // What the approved commit has that the default branch doesn't.
    private void GivenAhead(params string[] commits) =>
        _github.CompareAsync(7, "org", "repo", "main", Arg.Any<string>())
            .Returns(new GitHubComparison(commits, [], false));

    private Task<VerificationChecklistDto> Confirm(Guid userId, SnapshotFeature feature, string? note = Tried) =>
        _service.ConfirmFeatureAsync(userId, _workspaceId, 2, feature.FeatureId,
            new ConfirmVerificationFeatureRequest { Note = note });

    private static VerificationFeatureDto FeatureOf(VerificationChecklistDto dto, SnapshotFeature feature) =>
        dto.Items.SelectMany(i => i.Features).Single(f => f.FeatureId == feature.FeatureId);

    private async Task ConfirmBothByBoth()
    {
        Approved(_a);
        Approved(_b);
        foreach (var user in new[] { _developer, _manager })
        {
            await Confirm(user, _a);
            await Confirm(user, _b);
        }
    }

    private async Task TickTheRest()
    {
        foreach (var key in VerificationItemKeys.All.Where(k => k != VerificationItemKeys.MainUserJourney))
        {
            await _service.CheckItemAsync(_manager, _workspaceId, 2, key, new CheckVerificationItemRequest { Checked = true });
        }
    }

    [Fact]
    public async Task Get_ShowsEachFeaturesAcceptanceCriteria_SoTheyCanBeCheckedAgainstThem()
    {
        _a.AcceptanceCriteria = "When I book, I see it.";
        GivenFeatureList();

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        var journey = result.Items.Single(i => i.Key == VerificationItemKeys.MainUserJourney);
        Assert.Equal(["When I book, I see it.", null], journey.Features.Select(f => f.AcceptanceCriteria));
    }

    [Fact]
    public async Task Get_ShowsTheLockedFeaturesUnderTheMainJourney_AndNoOthers()
    {
        GivenFeatureList();
        Approved(_a);
        NewestSubmissionOf(_b, BuildSubmissionStatus.Drift);

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        var journey = result.Items.Single(i => i.Key == VerificationItemKeys.MainUserJourney);
        Assert.Equal(["a", "b"], journey.Features.Select(f => f.Name));
        Assert.Equal(["approved", "in_progress"], journey.Features.Select(f => f.BuildStatus));
        Assert.All(journey.Features, f => Assert.Equal("default", f.AssignedBy));
        Assert.Equal(2, result.RequiredConfirmations);
        Assert.False(result.SoloWorkspace);
        Assert.True(result.Writable);
    }

    [Fact]
    public async Task Confirm_AFeatureNotApproved_IsRefused_WithoutAskingGitHub()
    {
        GivenFeatureList();
        NewestSubmissionOf(_a, BuildSubmissionStatus.InScope);

        await Assert.ThrowsAsync<VerificationFeatureNotApprovedException>(() => Confirm(_manager, _a));

        Assert.Empty(_github.ReceivedCalls());
        await _checklists.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task Confirm_ACommitAlreadyInTheDefaultBranch_IsRecorded()
    {
        GivenFeatureList();
        Approved(_a);

        var result = await Confirm(_manager, _a);

        var confirmation = Assert.Single(FeatureOf(result, _a).Confirmations);
        Assert.True(confirmation.Counted);
        Assert.Equal(Tried, confirmation.Note);
        Assert.Equal("sha1", Assert.Single(_checklist.Confirmations).ApprovedSha);
        await _github.DidNotReceiveWithAnyArgs().GetMergedPullRequestsOfCommitAsync(default, default!, default!, default!);
        await _checklists.Received(1).SaveChangesAsync();
    }

    [Fact]
    public async Task Confirm_ACommitSquashMergedIntoTheDefaultBranch_IsRecorded()
    {
        GivenFeatureList();
        Approved(_a);
        GivenAhead("the original commit");
        _github.GetMergedPullRequestsOfCommitAsync(7, "org", "repo", "sha1")
            .Returns([new GitHubPullRequestRef(3, "sha1", "main")]);

        await Confirm(_manager, _a);

        Assert.Single(_checklist.Confirmations);
    }

    [Theory]
    [InlineData(null)] // never merged
    [InlineData("develop")] // merged, but not into what production is built from
    public async Task Confirm_ACommitNotInTheDefaultBranch_IsRefused(string? mergedInto)
    {
        GivenFeatureList();
        Approved(_a);
        GivenAhead("the feature");
        _github.GetMergedPullRequestsOfCommitAsync(7, "org", "repo", "sha1")
            .Returns(mergedInto is null ? [] : [new GitHubPullRequestRef(3, "sha1", mergedInto)]);

        await Assert.ThrowsAsync<VerificationFeatureNotMergedException>(() => Confirm(_manager, _a));

        Assert.Empty(_checklist.Confirmations);
    }

    [Fact]
    public async Task Confirm_ACommitGitHubDoesNotKnow_IsRefused()
    {
        GivenFeatureList();
        Approved(_a);
        _github.CompareAsync(7, "org", "repo", "main", "sha1").Returns((GitHubComparison?)null);

        await Assert.ThrowsAsync<VerificationFeatureNotMergedException>(() => Confirm(_manager, _a));
    }

    [Fact]
    public async Task Confirm_WhileGovernanceIsSuspended_OrWithoutARepo_IsRefused()
    {
        var workspace = GivenFeatureList();
        Approved(_a);

        workspace.GovernanceSuspendedAt = DateTime.UtcNow;
        await Assert.ThrowsAsync<GovernanceSuspendedException>(() => Confirm(_manager, _a));

        workspace.GitHubInstallationId = null;
        await Assert.ThrowsAsync<WorkspaceRepoNotLinkedException>(() => Confirm(_manager, _a));
    }

    [Fact]
    public async Task Confirm_WithoutSayingWhatWasTried_OrAFeatureNotLocked_IsBadRequest()
    {
        GivenFeatureList();
        Approved(_a);

        await Assert.ThrowsAsync<VerificationNoteRequiredException>(() => Confirm(_manager, _a, "ok"));
        await Assert.ThrowsAsync<VerificationFeatureUnknownException>(() => Confirm(_manager, _replaced));
        await _checklists.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task ATeamOfTwo_NeedsBoth_AndSaysWhoCheckedWhose()
    {
        GivenFeatureList();
        Approved(_a);

        var first = await Confirm(_developer, _a);
        Assert.False(FeatureOf(first, _a).Done);
        Assert.Equal("self", Assert.Single(FeatureOf(first, _a).Confirmations).Kind);

        var second = await Confirm(_manager, _a);
        Assert.True(FeatureOf(second, _a).Done);
        Assert.Equal("cross", FeatureOf(second, _a).Confirmations.Single(c => c.UserId == _manager).Kind);
    }

    [Fact]
    public async Task ASoloWorkspace_NeedsOneConfirmation_AndSaysSo()
    {
        GivenFeatureList();
        GivenTeam(_manager);
        Approved(_a);

        var result = await Confirm(_manager, _a);

        Assert.True(result.SoloWorkspace);
        Assert.Equal(1, result.RequiredConfirmations);
        Assert.True(FeatureOf(result, _a).Done);
    }

    [Theory]
    [InlineData("new commit", "code_changed")]
    [InlineData("new submit", "code_changed")]
    [InlineData("left", "left_workspace")]
    [InlineData("locked", "account_locked")]
    public async Task AConfirmation_StopsCounting_AndSaysWhy(string what, string reason)
    {
        GivenFeatureList();
        Approved(_a);
        await Confirm(_developer, _a);

        switch (what)
        {
            case "new commit": Approved(_a, "sha2"); break;
            case "new submit": NewestSubmissionOf(_a, BuildSubmissionStatus.Analyzing); break;
            case "left": GivenTeam(_manager); break;
            case "locked": GivenMembers(Member(_manager), Member(_developer, UserStatus.Locked)); break;
        }

        var result = await _service.GetAsync(_manager, _workspaceId, 2);

        var confirmation = Assert.Single(FeatureOf(result, _a).Confirmations);
        Assert.False(confirmation.Counted);
        Assert.Equal(reason, confirmation.NotCountedReason);
    }

    [Fact]
    public async Task Withdraw_TakesBackOnlyTheMembersOwn()
    {
        GivenFeatureList();
        Approved(_a);
        await Confirm(_developer, _a);
        await Confirm(_manager, _a);

        var result = await _service.WithdrawFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId);

        Assert.Equal(_developer, Assert.Single(FeatureOf(result, _a).Confirmations).UserId);
    }

    [Fact]
    public async Task TheLastTickOrConfirmation_AppendsVerifyCompleted_WithWhoCheckedWhat()
    {
        GivenFeatureList();
        await ConfirmBothByBoth();
        await TickTheRest();
        Assert.Single(Records(AuditTypes.VerifyCompleted));

        await _service.WithdrawFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId);
        var result = await Confirm(_manager, _a);

        Assert.True(result.AllItemsChecked);
        var records = Records(AuditTypes.VerifyCompleted);
        Assert.Equal(2, records.Count);
        Assert.Contains("\"kind\":\"cross\"", records[1].Payload);
        Assert.Contains("\"kind\":\"self\"", records[1].Payload);
        Assert.Contains("\"sha\":\"sha1\"", records[1].Payload);
    }

    [Fact]
    public async Task GetReadiness_AfterNewCodeIsApproved_IsNoLongerComplete()
    {
        GivenFeatureList();
        await ConfirmBothByBoth();
        await TickTheRest();
        Assert.True((await _service.GetReadinessAsync(_workspaceId, 2)).AllItemsChecked);

        Approved(_a, "sha2", DateTime.UtcNow.AddMinutes(1));
        var readiness = await _service.GetReadinessAsync(_workspaceId, 2);

        // The feature has to be tried again, and so does everything ticked before the new code.
        Assert.False(readiness.AllItemsChecked);
        Assert.Equal(VerificationItemKeys.All, readiness.MissingItems);
        Assert.Null(readiness.CompletedAt);
    }

    [Fact]
    public async Task CheckItem_BeforeTheFeaturesAreConfirmed_OrOnAnItemWithFeatures_IsConflict()
    {
        GivenFeatureList();
        var request = new CheckVerificationItemRequest { Checked = true };

        await Assert.ThrowsAsync<VerificationFeaturesNotVerifiedException>(() =>
            _service.CheckItemAsync(_manager, _workspaceId, 2, VerificationItemKeys.BasicCrud, request));
        await Assert.ThrowsAsync<VerificationItemHasFeaturesException>(() =>
            _service.CheckItemAsync(_manager, _workspaceId, 2, VerificationItemKeys.MainUserJourney, request));
    }

    [Fact]
    public async Task MoveFeature_IsTheManagersToDo()
    {
        GivenFeatureList();
        var request = new MoveVerificationFeatureRequest { ItemKey = VerificationItemKeys.BasicCrud };

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() =>
            _service.MoveFeatureAsync(_developer, _workspaceId, 2, _a.FeatureId, request));

        var result = await _service.MoveFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId, request);

        var crud = result.Items.Single(i => i.Key == VerificationItemKeys.BasicCrud);
        Assert.Equal("manager", Assert.Single(crud.Features).AssignedBy);
    }

    [Fact]
    public async Task AnItemWithFeatures_CannotBeSkipped_AndASkippedItemTakesNone()
    {
        GivenFeatureList();
        var skip = new SetVerificationItemApplicabilityRequest { Applicable = false, Reason = "The product has no accounts" };
        await _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.Authentication, skip);

        await Assert.ThrowsAsync<VerificationTargetNotApplicableException>(() => _service.MoveFeatureAsync(
            _manager, _workspaceId, 2, _a.FeatureId,
            new MoveVerificationFeatureRequest { ItemKey = VerificationItemKeys.Authentication }));

        await _service.MoveFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId,
            new MoveVerificationFeatureRequest { ItemKey = VerificationItemKeys.BasicCrud });
        await Assert.ThrowsAsync<VerificationItemHasFeaturesException>(() =>
            _service.SetApplicabilityAsync(_manager, _workspaceId, 2, VerificationItemKeys.BasicCrud, skip));
    }

    private async Task EveryWriteIsRefused<TException>() where TException : Exception
    {
        await Assert.ThrowsAsync<TException>(() => Confirm(_manager, _a));
        await Assert.ThrowsAsync<TException>(() =>
            _service.WithdrawFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId));
        await Assert.ThrowsAsync<TException>(() => _service.MoveFeatureAsync(_manager, _workspaceId, 2, _a.FeatureId,
            new MoveVerificationFeatureRequest { ItemKey = VerificationItemKeys.BasicCrud }));
        await Assert.ThrowsAsync<TException>(() => _service.CheckItemAsync(_manager, _workspaceId, 2,
            VerificationItemKeys.BasicCrud, new CheckVerificationItemRequest { Checked = true }));
        await Assert.ThrowsAsync<TException>(() => _service.SetApplicabilityAsync(_manager, _workspaceId, 2,
            VerificationItemKeys.BasicCrud, new SetVerificationItemApplicabilityRequest { Applicable = true }));
        await _checklists.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task AShippedVersion_TakesNoMoreChanges()
    {
        GivenFeatureList();
        Approved(_a);
        _cards.ExistsAsync(_workspaceId, 2).Returns(true);

        await EveryWriteIsRefused<VerificationVersionShippedException>();
    }

    [Fact]
    public async Task AReplacedVersion_TakesNoMoreChanges()
    {
        GivenFeatureList();
        Approved(_a);
        _checklists.GetLatestVersionAsync(_workspaceId).Returns(3);

        await EveryWriteIsRefused<VerificationVersionNotLatestException>();
        Assert.False((await _service.GetAsync(_manager, _workspaceId, 2)).Writable);
    }

    [Fact]
    public async Task AShippedVersion_StillReadsAsItWasShipped()
    {
        GivenFeatureList();
        var shippedAt = DateTime.UtcNow.AddDays(-2);
        var card = new ShipCard { WorkspaceId = _workspaceId, SnapshotVersion = 2, VerificationCompletedAt = shippedAt };
        _cards.GetByVersionAsync(_workspaceId, 2).Returns(card);
        _cards.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<ShipCard> { card });
        _checklists.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<VerificationChecklist> { _checklist });
        GivenTeam();

        var detail = await _service.GetAsync(_manager, _workspaceId, 2);
        var summary = Assert.Single(await _service.GetAllAsync(_manager, _workspaceId));
        var readiness = await _service.GetReadinessAsync(_workspaceId, 2);

        Assert.True(detail.Shipped);
        Assert.False(detail.Writable);
        Assert.True(detail.AllItemsChecked);
        Assert.Equal(shippedAt, detail.CompletedAt);
        Assert.Equal(0, summary.MissingCount);
        Assert.True(readiness.AllItemsChecked);
    }

    // ---- what SHIP and NBA read ----

    [Fact]
    public async Task GetReadiness_NoChecklist_IsMissing()
    {
        var readiness = await _service.GetReadinessAsync(_workspaceId, 9);

        Assert.False(readiness.Exists);
        Assert.False(readiness.AllItemsChecked);
        Assert.Null(readiness.ChecklistId);
    }

    [Fact]
    public async Task GetReadiness_ItemsMissing_ListsThem()
    {
        await _service.CheckItemAsync(_manager, _workspaceId, 2, VerificationItemKeys.MainUserJourney,
            new CheckVerificationItemRequest { Checked = true });

        var readiness = await _service.GetReadinessAsync(_workspaceId, 2);

        Assert.True(readiness.Exists);
        Assert.False(readiness.AllItemsChecked);
        Assert.Equal(
            [VerificationItemKeys.Authentication, VerificationItemKeys.ProductionConfig, VerificationItemKeys.BasicCrud, VerificationItemKeys.ErrorHandling],
            readiness.MissingItems);
        Assert.Equal(_checklist.Id, readiness.ChecklistId);
    }

    [Fact]
    public async Task GetReadiness_Complete_HasNoMissingItems_AndTheTimeItWasDone()
    {
        await TickEverythingExcept("none");

        var readiness = await _service.GetReadinessAsync(_workspaceId, 2);

        Assert.True(readiness.AllItemsChecked);
        Assert.Empty(readiness.MissingItems);
        Assert.NotNull(readiness.CompletedAt);
    }

    [Fact]
    public async Task GetReadiness_ChecksNobodysAccess()
    {
        await _service.GetReadinessAsync(_workspaceId, 2);

        await _guard.DidNotReceiveWithAnyArgs().GetWorkspaceAsMemberAsync(default, default);
        await _guard.DidNotReceiveWithAnyArgs().GetWorkspaceAsManagerAsync(default, default);
    }
    // ---------- "not working" reports (BE-5) ----------

    private const string Broken = "Booking a slot shows an error";

    private void GivenNeedsFixList()
    {
        GivenFeatureList();
        _checklists.GetLatestVersionAsync(_workspaceId).Returns(2);
    }

    private Task<NeedsFixDto> Report(Guid userId, SnapshotFeature feature, string note = Broken) =>
        _service.ReportNeedsFixAsync(userId, _workspaceId, feature.FeatureId, new ReportNeedsFixRequest { Note = note });

    private Task<NeedsFixDto> Dismiss(Guid userId, SnapshotFeature feature) =>
        _service.DismissNeedsFixAsync(userId, _workspaceId, feature.FeatureId,
            new DismissNeedsFixRequest { Reason = "  It works on the live site  " });

    [Fact]
    public async Task Report_IsAboutTheApprovedCode_AndTheFeatureIsNoLongerVerified()
    {
        GivenNeedsFixList();
        await ConfirmBothByBoth();
        Assert.True(FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a).Done);

        var report = await Report(_developer, _a, "  " + Broken + "  ");

        Assert.Equal(_developer, report.ReportedByUserId);
        Assert.Equal(Broken, report.Note);
        Assert.Equal("sha1", report.ApprovedSha);
        Assert.Null(report.DismissedByUserId);
        var feature = FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a);
        Assert.False(feature.Done);
        Assert.Equal(Broken, feature.NeedsFix!.Note);
        Assert.Null(FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _b).NeedsFix);
        Assert.Single(Records(AuditTypes.NeedsFixReported));
        await _needsFix.Received(1).SaveChangesAsync();
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.VerificationNeedsFixUpdated, Arg.Any<object>());
    }

    [Fact]
    public async Task Report_StopsTheVersionFromShipping()
    {
        GivenNeedsFixList();
        await ConfirmBothByBoth();
        await TickTheRest();
        Assert.True((await _service.GetReadinessAsync(_workspaceId, 2)).AllItemsChecked);

        await Report(_developer, _a);

        var readiness = await _service.GetReadinessAsync(_workspaceId, 2);
        Assert.False(readiness.AllItemsChecked);
        Assert.Contains(VerificationItemKeys.MainUserJourney, readiness.MissingItems);
    }

    [Fact]
    public async Task Report_OnAFeatureNotApproved_IsRefused()
    {
        GivenNeedsFixList();
        NewestSubmissionOf(_a, BuildSubmissionStatus.InScope);

        await Assert.ThrowsAsync<VerificationFeatureNotApprovedException>(() => Report(_developer, _a));
        Assert.Empty(_reports);
    }

    [Fact]
    public async Task Report_WhileOneHolds_IsRefused()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);

        await Assert.ThrowsAsync<VerificationNeedsFixActiveException>(() => Report(_manager, _a));
        Assert.Single(_reports);
    }

    [Fact]
    public async Task Report_OnAFeatureNotOnTheList_OrOnAShippedVersion_IsRefused()
    {
        GivenNeedsFixList();
        Approved(_a);

        await Assert.ThrowsAsync<VerificationFeatureUnknownException>(() => Report(_developer, _replaced));

        _cards.ExistsAsync(_workspaceId, 2).Returns(true);
        await Assert.ThrowsAsync<VerificationVersionShippedException>(() => Report(_developer, _a));
    }

    [Fact]
    public async Task Report_BeforeAnyVersionIsLocked_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => Report(_developer, _a));
    }

    [Fact]
    public async Task Confirm_WhileAReportHolds_IsRefused_WithoutAskingGitHub()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);
        _github.ClearReceivedCalls();

        await Assert.ThrowsAsync<VerificationNeedsFixActiveException>(() => Confirm(_manager, _a));
        await _github.DidNotReceiveWithAnyArgs().CompareAsync(default, default!, default!, default!, default!);
    }

    [Fact]
    public async Task Withdraw_ByTheReporter_RemovesIt_AndFinishingTheListAgainIsRecorded()
    {
        GivenNeedsFixList();
        await ConfirmBothByBoth();
        await TickTheRest();
        await Report(_developer, _a);
        var completedBefore = Records(AuditTypes.VerifyCompleted).Count;

        await _service.WithdrawNeedsFixAsync(_developer, _workspaceId, _a.FeatureId);

        Assert.Empty(_reports);
        var dto = await _service.GetAsync(_manager, _workspaceId, 2);
        Assert.Null(FeatureOf(dto, _a).NeedsFix);
        Assert.True(dto.AllItemsChecked);
        Assert.Single(Records(AuditTypes.NeedsFixWithdrawn));
        Assert.Equal(completedBefore + 1, Records(AuditTypes.VerifyCompleted).Count);
    }

    [Fact]
    public async Task Withdraw_BySomeoneElse_IsRefused()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);

        await Assert.ThrowsAsync<VerificationNeedsFixNotReporterException>(
            () => _service.WithdrawNeedsFixAsync(_manager, _workspaceId, _a.FeatureId));
        Assert.Single(_reports);
    }

    [Fact]
    public async Task Withdraw_WithoutAReport_IsNotFound()
    {
        GivenNeedsFixList();
        Approved(_a);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.WithdrawNeedsFixAsync(_developer, _workspaceId, _a.FeatureId));
    }

    [Fact]
    public async Task Dismiss_ByTheManager_KeepsTheReportShownAsDismissed_AndTheFeatureCountsAgain()
    {
        GivenNeedsFixList();
        await ConfirmBothByBoth();
        await Report(_developer, _a);

        var dismissed = await Dismiss(_manager, _a);

        Assert.Equal(_manager, dismissed.DismissedByUserId);
        Assert.Equal("It works on the live site", dismissed.DismissedReason);
        Assert.False(dismissed.DismissedBySelf);
        var feature = FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a);
        Assert.True(feature.Done);
        Assert.Equal(_manager, feature.NeedsFix!.DismissedByUserId);
        var record = Assert.Single(Records(AuditTypes.NeedsFixDismissed));
        Assert.Contains("\"dismissedBySelf\":false", record.Payload);
    }

    [Fact]
    public async Task Dismiss_ByTheManagerWhoWroteTheApprovedCode_SaysSo()
    {
        GivenNeedsFixList();
        Approved(_a);
        _newest[_a.FeatureId].SubmittedByUserId = _manager;
        await Report(_developer, _a);

        var dismissed = await Dismiss(_manager, _a);

        Assert.True(dismissed.DismissedBySelf);
        Assert.Contains("\"dismissedBySelf\":true", Assert.Single(Records(AuditTypes.NeedsFixDismissed)).Payload);
    }

    [Fact]
    public async Task Dismiss_ByADeveloper_IsRefused()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() => Dismiss(_developer, _a));
        Assert.Null(_reports.Single().DismissedAt);
    }

    [Fact]
    public async Task ANewerApprovedCommit_LeavesTheReportBehind_AndANewOneTakesItsPlace()
    {
        GivenNeedsFixList();
        Approved(_a, "sha1");
        await Report(_developer, _a);

        Approved(_a, "sha2");

        Assert.Null(FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a).NeedsFix);
        var again = await Report(_manager, _a, "Still broken after the fix");
        Assert.Equal("sha2", again.ApprovedSha);
        var only = Assert.Single(_reports);
        Assert.Equal(_manager, only.ReportedByUserId);
    }

    [Fact]
    public async Task AReportAfterADismissal_TakesItsPlace()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);
        await Dismiss(_manager, _a);

        var again = await Report(_developer, _a, "Broken again on the phone");

        Assert.Null(again.DismissedByUserId);
        Assert.Null(Assert.Single(_reports).DismissedAt);
        Assert.False(FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a).Done);
    }

    [Fact]
    public async Task AShippedList_ShowsNoReport()
    {
        GivenNeedsFixList();
        Approved(_a);
        await Report(_developer, _a);
        _cards.GetByVersionAsync(_workspaceId, 2).Returns(new ShipCard { VerificationCompletedAt = DateTime.UtcNow });

        var feature = FeatureOf(await _service.GetAsync(_manager, _workspaceId, 2), _a);

        Assert.Null(feature.NeedsFix);
        Assert.True(feature.Done);
    }
}
