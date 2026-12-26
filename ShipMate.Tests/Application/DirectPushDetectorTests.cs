using NSubstitute;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Policies;

namespace ShipMate.Tests.Application;

public class DirectPushDetectorTests
{
    private const string Approved = "1111111111111111111111111111111111111111";
    private const string Foreign = "2222222222222222222222222222222222222222";
    private const string MainOld = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string MainNew = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string MainNewer = "dddddddddddddddddddddddddddddddddddddddd";
    private const string CommitOne = "c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1";
    private const string CommitTwo = "c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2c2";
    private const string CommitThree = "c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3c3";

    private readonly IGitHubAppService _app = Substitute.For<IGitHubAppService>();
    private readonly IFeatureAssignmentRepository _assignments = Substitute.For<IFeatureAssignmentRepository>();
    private readonly InMemoryAuditTrailRepository _auditEntries = new();
    private readonly DirectPushDetector _detector;
    private readonly Workspace _workspace = new()
    {
        GitHubRepoOwner = "clinic", GitHubRepoName = "booking", GitHubInstallationId = 4242
    };
    private readonly FeatureAssignment _assignment = new()
    {
        FeatureId = Guid.NewGuid(), BranchName = "feature/x-me", LastApprovedSha = Approved
    };

    public DirectPushDetectorTests()
    {
        _detector = new DirectPushDetector(_app, new AuditTrail(_auditEntries), _assignments);
        // What the database holds is what was loaded, unless a test says an approval finished in between.
        _assignments.GetLastApprovedShaAsync(_assignment.Id).Returns(_ => _assignment.LastApprovedSha);

        _workspace.LastAuditedMainSha = MainOld;
        _app.GetDefaultBranchAsync(4242, "clinic", "booking").Returns("main");
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Approved);
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "main").Returns(MainOld);
    }

    private Task Detect() => _detector.DetectAsync(_workspace, _assignment);

    // The first look, or the second one it asked for.
    private Task<MainCheck?> CheckMain(MainCheck? check = null) =>
        _detector.CheckMainAsync(_workspace, check ?? new MainCheck(_workspace.Id));

    private void GivenNoPullRequest(string commit) =>
        _app.GetMergedPullRequestsOfCommitAsync(4242, "clinic", "booking", commit).Returns(new List<GitHubPullRequestRef>());

    private void GivenNewMainCommits(bool truncated = false, params string[] commits)
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "main").Returns(MainNew);
        _app.CompareAsync(4242, "clinic", "booking", MainOld, MainNew)
            .Returns(new GitHubComparison([], [], truncated, commits));
    }

    private void GivenPullRequest(string commit, string headSha, bool passing)
    {
        _app.GetMergedPullRequestsOfCommitAsync(4242, "clinic", "booking", commit)
            .Returns(new List<GitHubPullRequestRef> { new(1, headSha) });
        _app.HasPassingScopeCheckAsync(4242, "clinic", "booking", headSha).Returns(passing);
    }

    // ---- the feature branch ----

    [Fact]
    public async Task AFeatureBranchAtTheLastApprovedCommit_IsFine()
    {
        await Detect();

        Assert.Empty(_auditEntries.Entries);
    }

    // An approval that finished while the submit was talking to GitHub moved the branch with the Bot. The assignment
    // the submit loaded still has the commit before it, but the database already has the new one.
    [Fact]
    public async Task ABranchMovedByAnApprovalThatFinishedMeanwhile_IsNotADirectPush()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);
        _assignments.GetLastApprovedShaAsync(_assignment.Id).Returns(Foreign);

        await Detect();

        Assert.Empty(_auditEntries.Entries);
        Assert.Null(_assignment.FlaggedHeadSha);
    }

    [Fact]
    public async Task AFirstApprovalThatFinishedMeanwhile_IsNotADirectPushEither()
    {
        _assignment.LastApprovedSha = null;
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);
        _app.CompareAsync(4242, "clinic", "booking", "main", Foreign)
            .Returns(new GitHubComparison([], [], false, [Foreign]));
        _assignments.GetLastApprovedShaAsync(_assignment.Id).Returns(Foreign);

        await Detect();

        Assert.Empty(_auditEntries.Entries);
    }

    [Fact]
    public async Task ABranchMovedByHand_IsStillRecorded_WhenTheDatabaseHasNoNewerApproval()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);

        await Detect();

        Assert.Single(_auditEntries.Entries);
        await _assignments.Received(1).GetLastApprovedShaAsync(_assignment.Id);
    }

    [Fact]
    public async Task AFeatureBranchMovedByHand_IsRecordedOnce()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);

        await Detect();
        await Detect();

        var record = Assert.Single(_auditEntries.Entries);
        Assert.Equal(AuditTypes.DirectPushDetected, record.AuditType);
        Assert.Null(record.ActorUserId);
        Assert.Contains(Foreign, record.Payload);
        Assert.Contains(Approved, record.Payload);
        Assert.Equal(Foreign, _assignment.FlaggedHeadSha);
    }

    [Fact]
    public async Task AFurtherPushToTheSameBranch_IsRecordedAgain()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);
        await Detect();
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me")
            .Returns("3333333333333333333333333333333333333333");

        await Detect();

        Assert.Equal(2, _auditEntries.Entries.Count);
    }

    [Fact]
    public async Task ABranchNothingWasApprovedOnYet_WithCommitsBeyondMain_IsRecorded()
    {
        _assignment.LastApprovedSha = null;
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);
        _app.CompareAsync(4242, "clinic", "booking", "main", Foreign)
            .Returns(new GitHubComparison([], [], false, [Foreign]));

        await Detect();

        Assert.Single(_auditEntries.Entries);
    }

    [Fact]
    public async Task ABranchNothingWasApprovedOnYet_StillWithinMain_IsFine()
    {
        _assignment.LastApprovedSha = null;
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(MainOld);
        _app.CompareAsync(4242, "clinic", "booking", "main", MainOld)
            .Returns(new GitHubComparison([], [], false, []));

        await Detect();

        Assert.Empty(_auditEntries.Entries);
    }

    [Fact]
    public async Task AFeatureBranchThatIsGone_IsNotAFinding()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns((string?)null);

        await Detect();

        Assert.Empty(_auditEntries.Entries);
    }

    // The default branch has its own check, run apart from the submit.
    [Fact]
    public async Task CheckingTheFeatureBranch_LeavesTheDefaultBranchAlone()
    {
        GivenNewMainCommits(commits: CommitOne);
        _app.GetMergedPullRequestsOfCommitAsync(4242, "clinic", "booking", CommitOne)
            .Returns(new List<GitHubPullRequestRef>());

        await Detect();

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
        await _app.DidNotReceive().GetBranchHeadShaAsync(4242, "clinic", "booking", "main");
    }

    // ---- the default branch ----

    [Fact]
    public async Task TheFirstLook_OnlyMarksWhereCheckingStarts()
    {
        _workspace.LastAuditedMainSha = null;

        await CheckMain();

        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
        Assert.Empty(_auditEntries.Entries);
        await _app.DidNotReceiveWithAnyArgs().CompareAsync(default, default!, default!, default!, default!);
    }

    [Fact]
    public async Task NothingNewOnMain_DoesNothing()
    {
        await CheckMain();

        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
        await _app.DidNotReceiveWithAnyArgs().CompareAsync(default, default!, default!, default!, default!);
    }

    [Fact]
    public async Task ACommitThatCameThroughACheckedPullRequest_IsFine()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenPullRequest(CommitOne, "pr-head", passing: true);

        await CheckMain();

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainNew, _workspace.LastAuditedMainSha);
    }

    // GitHub links a merged pull request to its commits a moment after the merge.
    [Fact]
    public async Task ACommitWithoutAPullRequest_IsNotRecordedAtTheFirstLook_ButLookedAtAgain()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);

        var again = await CheckMain();

        Assert.Equal(new MainCheck(_workspace.Id, IsRetry: true, HeadSha: MainNew), again);
        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task ACommitStillWithoutAPullRequestAtTheSecondLook_IsRecordedOnce()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);

        var again = await CheckMain(await CheckMain());

        Assert.Null(again);
        var record = Assert.Single(_auditEntries.Entries);
        Assert.Contains("NO_PULL_REQUEST", record.Payload);
        Assert.Contains(CommitOne, record.Payload);
        Assert.Equal(MainNew, _workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task ACommitLinkedToItsPullRequestByTheSecondLook_IsFine()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);
        var again = await CheckMain();
        GivenPullRequest(CommitOne, "pr-head", passing: true);

        await CheckMain(again);

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainNew, _workspace.LastAuditedMainSha);
    }

    // A pull request merged after the first look has had no time to be linked yet: its own push brings its own wait.
    [Fact]
    public async Task TheSecondLook_GoesNoFurtherThanTheFirst()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);
        var again = await CheckMain();
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "main").Returns(MainNewer);
        GivenNoPullRequest(CommitThree);

        await CheckMain(again);

        var record = Assert.Single(_auditEntries.Entries);
        Assert.Contains(CommitOne, record.Payload);
        Assert.Equal(MainNew, _workspace.LastAuditedMainSha);
        await _app.DidNotReceive().CompareAsync(4242, "clinic", "booking", Arg.Any<string>(), MainNewer);
    }

    // Another check went past this head meanwhile and recorded what it found.
    [Fact]
    public async Task ASecondLookThatComesLate_DoesNotMoveTheBookmarkBack()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);
        var again = await CheckMain();
        _workspace.LastAuditedMainSha = MainNewer;
        _app.CompareAsync(4242, "clinic", "booking", MainNewer, MainNew).Returns(new GitHubComparison([], [], false, []));

        await CheckMain(again);

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainNewer, _workspace.LastAuditedMainSha);
    }

    // The commit the first look saw may not even be in the repository linked now.
    [Fact]
    public async Task ASecondLookAfterTheRepositoryWasUnlinked_DoesNothing()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);
        var again = await CheckMain();
        _workspace.LastAuditedMainSha = null;

        await CheckMain(again);

        Assert.Empty(_auditEntries.Entries);
        Assert.Null(_workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task ASecondLookThatGitHubCantCompare_RecordsNoRewrite()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenNoPullRequest(CommitOne);
        var again = await CheckMain();
        _app.CompareAsync(4242, "clinic", "booking", MainOld, MainNew).Returns((GitHubComparison?)null);

        await CheckMain(again);

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
    }

    // Writing some findings now and the rest later would need a bookmark in the middle of the list.
    [Fact]
    public async Task WhileWaiting_TheOtherFindingsWaitToo()
    {
        GivenNewMainCommits(commits: [CommitOne, CommitTwo]);
        GivenPullRequest(CommitOne, "pr-head", passing: false);
        GivenNoPullRequest(CommitTwo);

        var again = await CheckMain();

        Assert.Empty(_auditEntries.Entries);

        await CheckMain(again);

        Assert.Equal(2, _auditEntries.Entries.Count);
    }

    // The main branch moved back: what the bookmark points at was checked already.
    [Fact]
    public async Task NothingPastTheBookmark_LeavesItWhereItIs()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "main").Returns(MainNew);
        _app.CompareAsync(4242, "clinic", "booking", MainOld, MainNew).Returns(new GitHubComparison([], [], false, []));

        Assert.Null(await CheckMain());

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task ACommitFromAPullRequestWithoutTheShipMateCheck_IsRecorded()
    {
        GivenNewMainCommits(commits: CommitOne);
        GivenPullRequest(CommitOne, "pr-head", passing: false);

        var again = await CheckMain();

        // The pull request is known: nothing to wait for.
        Assert.Null(again);
        Assert.Contains("NO_SCOPE_CHECK", Assert.Single(_auditEntries.Entries).Payload);
    }

    [Fact]
    public async Task SeveralCommitsOfOnePullRequest_AskGitHubAboutItsCheckOnlyOnce()
    {
        GivenNewMainCommits(commits: [CommitOne, CommitTwo]);
        GivenPullRequest(CommitOne, "pr-head", passing: true);
        GivenPullRequest(CommitTwo, "pr-head", passing: true);

        await CheckMain();

        await _app.Received(1).HasPassingScopeCheckAsync(4242, "clinic", "booking", "pr-head");
    }

    [Fact]
    public async Task OnlyTheOffendingCommitsAreRecorded()
    {
        GivenNewMainCommits(commits: [CommitOne, CommitTwo]);
        GivenPullRequest(CommitOne, "pr-head", passing: true);
        GivenNoPullRequest(CommitTwo);

        await CheckMain(await CheckMain());

        var record = Assert.Single(_auditEntries.Entries);
        Assert.Contains(CommitTwo, record.Payload);
    }

    [Fact]
    public async Task AMainWhoseHistoryWasRewritten_IsRecordedAndTheBookmarkMovesOn()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "main").Returns(MainNew);
        _app.CompareAsync(4242, "clinic", "booking", MainOld, MainNew).Returns((GitHubComparison?)null);

        await CheckMain();

        Assert.Contains("HISTORY_REWRITTEN", Assert.Single(_auditEntries.Entries).Payload);
        Assert.Equal(MainNew, _workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task MoreCommitsThanGitHubLists_ContinueFromTheLastOneExamined()
    {
        GivenNewMainCommits(truncated: true, commits: [CommitOne, CommitTwo]);
        GivenPullRequest(CommitOne, "pr-head", passing: true);
        GivenPullRequest(CommitTwo, "pr-head", passing: true);

        await CheckMain();

        Assert.Equal(CommitTwo, _workspace.LastAuditedMainSha);
    }

    // ---- never in the way ----

    [Fact]
    public async Task WhenGitHubFailsHalfWay_NothingIsRecordedAndTheBookmarkStays()
    {
        GivenNewMainCommits(commits: [CommitOne, CommitTwo]);
        GivenPullRequest(CommitOne, "pr-head", passing: false);
        _app.GetMergedPullRequestsOfCommitAsync(4242, "clinic", "booking", CommitTwo)
            .Returns(Task.FromException<IReadOnlyList<GitHubPullRequestRef>>(new GitHubRequestFailedException()));

        await CheckMain();

        Assert.Empty(_auditEntries.Entries);
        Assert.Equal(MainOld, _workspace.LastAuditedMainSha);
    }

    [Fact]
    public async Task WhenGitHubIsDown_TheDetectionEndsQuietly()
    {
        _app.GetDefaultBranchAsync(4242, "clinic", "booking")
            .Returns(Task.FromException<string>(new GitHubRequestFailedException()));

        Assert.Null(await Record.ExceptionAsync(Detect));
        Assert.Null(await Record.ExceptionAsync(() => CheckMain()));
    }

    [Fact]
    public async Task TheRecordsFormAnIntactChain()
    {
        _app.GetBranchHeadShaAsync(4242, "clinic", "booking", "feature/x-me").Returns(Foreign);
        GivenNewMainCommits(commits: [CommitOne, CommitTwo]);
        _app.GetMergedPullRequestsOfCommitAsync(4242, "clinic", "booking", Arg.Any<string>())
            .Returns(new List<GitHubPullRequestRef>());

        await Detect();
        await CheckMain(await CheckMain());

        Assert.Equal(3, _auditEntries.Entries.Count);
        Assert.Null(AuditChain.FindFirstBroken(_auditEntries.Entries));
    }
}
