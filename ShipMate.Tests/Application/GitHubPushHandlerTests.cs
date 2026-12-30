using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Tests.Application;

public class GitHubPushHandlerTests
{
    private const string Commit = "6113728f27ae82c7b1a177c8d03f9e96e0adf246";
    private const string FeatureBranch = "feature/dat-lich-1a2b3c4d-octocat";
    private const string StagingRef = "refs/heads/staging/dat-lich-1a2b3c4d-octocat";
    private const long Installation = 4242;
    private const long DeveloperGitHubId = 583231;

    private readonly IFeatureAssignmentRepository _assignments = Substitute.For<IFeatureAssignmentRepository>();
    private readonly IBuildSubmissionRepository _submissions = Substitute.For<IBuildSubmissionRepository>();
    private readonly IGitHubAppService _app = Substitute.For<IGitHubAppService>();
    private readonly IBuildService _buildService = Substitute.For<IBuildService>();
    private readonly IMainBranchCheckService _mainChecks = Substitute.For<IMainBranchCheckService>();
    private readonly GitHubPushHandler _handler;

    private readonly Workspace _workspace = new()
    {
        GitHubRepoOwner = "Clinic", GitHubRepoName = "Booking", GitHubInstallationId = Installation
    };
    private readonly User _developer = new()
    {
        GitHubId = DeveloperGitHubId.ToString(), GitHubUsername = "octocat", Status = UserStatus.Active
    };
    private readonly FeatureAssignment _assignment;

    public GitHubPushHandlerTests()
    {
        _handler = new GitHubPushHandler(
            _assignments, _submissions, _app, _buildService, _mainChecks, NullLogger<GitHubPushHandler>.Instance);

        _assignment = Held(_workspace);
        _assignments.GetHeldByBranchNameAsync(FeatureBranch).Returns(_ => [_assignment]);
        _submissions.GetLatestAsync(_workspace.Id, _assignment.FeatureId).Returns((BuildSubmission?)null);
        GivenComparison(files: 1, truncated: false);
        _app.GetBranchHeadShaAsync(Installation, "Clinic", "Booking", StagingRef["refs/heads/".Length..]).Returns(Commit);
    }

    [Fact]
    public async Task APushOfTheDeveloperWhoHoldsTheFeature_IsSubmittedForThem()
    {
        await _handler.HandleAsync(Push(), "delivery-1");

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id,
            Arg.Is<SubmitBuildRequest>(r => r.BranchName == FeatureBranch && r.CommitSha == Commit));
        await _mainChecks.DidNotReceiveWithAnyArgs().QueueForRepositoryAsync(default, default!, default!, default, default);
    }

    // ---- the default branch ----

    [Fact]
    public async Task APushToTheDefaultBranch_QueuesItsCheck_AndSubmitsNothing()
    {
        await _handler.HandleAsync(Push(gitRef: "refs/heads/main", before: "0d1a26e67d8f5eaf1f6ba5c57fc3c7d91ac0fd1c"), null);

        await _mainChecks.Received(1).QueueForRepositoryAsync(
            Installation, "Clinic", "Booking", MainCheckTrigger.Push, "0d1a26e67d8f5eaf1f6ba5c57fc3c7d91ac0fd1c");
        await NothingWasLookedUpOrSubmitted();
    }

    [Fact]
    public async Task APushToTheDefaultBranchOfARepositoryWhoseDefaultIsAnother_IsNotChecked()
    {
        await _handler.HandleAsync(Push(gitRef: "refs/heads/main", defaultBranch: "develop"), null);

        await _mainChecks.DidNotReceiveWithAnyArgs().QueueForRepositoryAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task DeletingTheDefaultBranch_QueuesNoCheck()
    {
        await _handler.HandleAsync(Push(gitRef: "refs/heads/main", after: new string('0', 40), deleted: true), null);

        await _mainChecks.DidNotReceiveWithAnyArgs().QueueForRepositoryAsync(default, default!, default!, default, default);
        await NothingWasLookedUpOrSubmitted();
    }

    // ---- a staging branch ----

    // 1
    [Theory]
    [InlineData("refs/heads/feature/dat-lich-1a2b3c4d-octocat")]
    [InlineData("refs/heads/main")]
    [InlineData("refs/heads/staging/")]
    [InlineData("refs/tags/staging/dat-lich-1a2b3c4d-octocat")]
    [InlineData("staging/dat-lich-1a2b3c4d-octocat")]
    public async Task APushToAnotherBranch_IsNotSubmitted(string gitRef)
    {
        await _handler.HandleAsync(Push(gitRef: gitRef), null);

        await NothingWasLookedUpOrSubmitted();
    }

    // 1: what the Bot does after an approval.
    [Fact]
    public async Task DeletingTheStagingBranch_IsNotSubmitted()
    {
        await _handler.HandleAsync(Push(after: new string('0', 40), deleted: true), null);

        await NothingWasLookedUpOrSubmitted();
    }

    // 2
    [Fact]
    public async Task ABranchNoOneHolds_IsNotSubmitted()
    {
        _assignments.GetHeldByBranchNameAsync(FeatureBranch).Returns(_ => []);

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
    }

    // 3
    [Theory]
    [InlineData("someone-else", "Booking", Installation)]
    [InlineData("Clinic", "booking-fork", Installation)]
    [InlineData("Clinic", "Booking", 9999)]
    public async Task APushFromAnotherRepository_IsNotSubmitted(string owner, string repo, long installation)
    {
        await _handler.HandleAsync(Push(owner: owner, repo: repo, installation: installation), null);

        await NothingWasSubmitted();
    }

    // 3: a delivery to anything but the App's webhook has no installation.
    [Fact]
    public async Task APushWithoutAnInstallation_IsNotSubmitted()
    {
        await _handler.HandleAsync(Push(installation: null), null);

        await NothingWasSubmitted();
    }

    // 3: GitHub keeps the case the repository was created with; the workspace may have been linked typing another.
    [Fact]
    public async Task TheRepositoryName_IsComparedIgnoringCase()
    {
        await _handler.HandleAsync(Push(owner: "clinic", repo: "BOOKING"), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    // 3: another workspace holds a branch of the same name, on its own repository.
    [Fact]
    public async Task OnlyTheWorkspaceLinkedToThePushedRepository_GetsTheSubmit()
    {
        var other = Held(new Workspace { GitHubRepoOwner = "acme", GitHubRepoName = "shop", GitHubInstallationId = 7 });
        _assignments.GetHeldByBranchNameAsync(FeatureBranch).Returns(_ => [other, _assignment]);

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
        await _buildService.DidNotReceive().SubmitAsync(Arg.Any<Guid>(), other.WorkspaceId, Arg.Any<SubmitBuildRequest>());
    }

    // 3: two workspaces linked to the same repository can't be told apart: neither gets a submit made for it.
    [Fact]
    public async Task TwoWorkspacesHoldingTheBranchOfTheSameRepository_GetNoSubmit()
    {
        var twin = Held(new Workspace { GitHubRepoOwner = "Clinic", GitHubRepoName = "Booking", GitHubInstallationId = Installation });
        _assignments.GetHeldByBranchNameAsync(FeatureBranch).Returns(_ => [_assignment, twin]);

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
    }

    // 4
    [Theory]
    [InlineData(UserStatus.Locked)]
    [InlineData(UserStatus.Removed)]
    public async Task ADeveloperWhoseAccountIsNotActive_GetsNoSubmit(UserStatus status)
    {
        _developer.Status = status;

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
    }

    // 5
    [Fact]
    public async Task APushBySomeoneElse_IsNotSubmittedForTheDeveloper()
    {
        await _handler.HandleAsync(Push(senderId: 1001), null);

        await NothingWasSubmitted();
        await Recorded("PUSHED_BY_OTHER");
    }

    [Theory]
    [InlineData(1001L, 1)]
    [InlineData(null, 0)]
    public async Task APushThatANewerOneReplaced_RecordsNothing(long? sender, int files)
    {
        _app.GetBranchHeadShaAsync(Installation, "Clinic", "Booking", StagingRef["refs/heads/".Length..]).Returns(new string('9', 40));
        GivenComparison(files, truncated: false);

        await _handler.HandleAsync(sender is { } other ? Push(senderId: other) : Push(), null);

        await NothingWasRecorded();
    }

    [Fact]
    public async Task ARefusalForACommitANewerOneReplaced_RecordsNothing()
    {
        _app.GetBranchHeadShaAsync(Installation, "Clinic", "Booking", StagingRef["refs/heads/".Length..]).Returns(new string('9', 40));
        _buildService.SubmitAsync(default, default, default!).ThrowsAsyncForAnyArgs(new WorkspaceArchivedException());

        await _handler.HandleAsync(Push(), null);

        await NothingWasRecorded();
    }

    [Fact]
    public async Task SomeoneElsesPushOfACommitAlreadySubmitted_RecordsNothing()
    {
        GivenLatestSubmission(Commit, BuildSubmissionStatus.InScope);

        await _handler.HandleAsync(Push(senderId: 1001), null);

        await NothingWasRecorded();
    }

    // 5: a developer who disconnected GitHub can't be recognised.
    [Fact]
    public async Task ADeveloperWithoutAGitHubAccount_GetsNoSubmit()
    {
        _developer.GitHubId = null;

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
    }

    // 6: GitHub redelivered the push, or the developer pressed Submit for it.
    [Theory]
    [InlineData(BuildSubmissionStatus.Analyzing)]
    [InlineData(BuildSubmissionStatus.InScope)]
    [InlineData(BuildSubmissionStatus.Drift)]
    [InlineData(BuildSubmissionStatus.Approved)]
    public async Task ACommitAlreadySubmitted_IsNotSubmittedAgain(BuildSubmissionStatus status)
    {
        GivenLatestSubmission(Commit.ToUpperInvariant(), status);

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
        await _app.DidNotReceiveWithAnyArgs().CompareAsync(default, default!, default!, default!, default!);
    }

    // 6: redelivering is how a failed analysis is tried again.
    [Fact]
    public async Task ACommitWhoseAnalysisFailed_IsSubmittedAgain()
    {
        GivenLatestSubmission(Commit, BuildSubmissionStatus.Failed);

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    // The holder before was removed: what they sent in and never got approved can only be approved if sent again.
    [Fact]
    public async Task ACommitSubmittedByAnEarlierHolder_IsSubmittedAgain()
    {
        _submissions.GetLatestAsync(_workspace.Id, _assignment.FeatureId).Returns(
            new BuildSubmission { HeadSha = Commit, Status = BuildSubmissionStatus.InScope, SubmittedByUserId = Guid.NewGuid() });

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    [Fact]
    public async Task ANewCommitAfterAnEarlierSubmission_IsSubmitted()
    {
        GivenLatestSubmission("0d1a26e67d8f5eaf1f6ba5c57fc3c7d91ac0fd1c", BuildSubmissionStatus.Approved);

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    // 7: a staging branch made again from the main branch must not replace the approval of a feature already done.
    [Fact]
    public async Task ACommitWithNothingTheDefaultBranchLacks_IsNotSubmitted()
    {
        GivenComparison(files: 0, truncated: false);

        await _handler.HandleAsync(Push(), null);

        await _app.Received(1).CompareAsync(Installation, "Clinic", "Booking", "main", Commit);
        await NothingWasSubmitted();
    }

    // 7: GitHub stops listing past 300 files; an empty list that was cut off says nothing.
    [Fact]
    public async Task ACutOffComparison_StillSubmits()
    {
        GivenComparison(files: 0, truncated: true);

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    // 7: GitHub doesn't know the commit any more; the submit reports what is wrong.
    [Fact]
    public async Task NoComparison_LeavesItToTheSubmit()
    {
        _app.CompareAsync(Installation, "Clinic", "Booking", "main", Commit).Returns((GitHubComparison?)null);

        await _handler.HandleAsync(Push(), null);

        await _buildService.Received(1).SubmitAsync(_developer.Id, _workspace.Id, Arg.Any<SubmitBuildRequest>());
    }

    [Fact]
    public async Task APayloadWithoutTheDefaultBranch_IsComparedWithTheOneGitHubReports()
    {
        _app.GetDefaultBranchAsync(Installation, "Clinic", "Booking").Returns("develop");
        _app.CompareAsync(Installation, "Clinic", "Booking", "develop", Commit)
            .Returns(new GitHubComparison([], [], false));

        await _handler.HandleAsync(Push(defaultBranch: ""), null);

        await NothingWasSubmitted();
    }

    // The submit keeps every check of a submit from the web; what it refuses is logged, and the worker goes on.
    [Fact]
    public async Task ASubmitShipMateRefuses_IsNotAnError()
    {
        _buildService.SubmitAsync(default, default, default!).ReturnsForAnyArgs<BuildSubmissionDto>(_ => throw new CommitNotInStagingException());

        await _handler.HandleAsync(Push(), null);

        await _buildService.ReceivedWithAnyArgs(1).SubmitAsync(default, default, default!);
        // A newer push replaced the commit: that one speaks for itself.
        await NothingWasRecorded();
    }

    [Fact]
    public async Task ARefusedSubmit_RecordsItsErrorCode()
    {
        _buildService.SubmitAsync(default, default, default!)
            .ReturnsForAnyArgs<BuildSubmissionDto>(_ => throw new GitHubRequestFailedException());

        await _handler.HandleAsync(Push(), null);

        await Recorded(new GitHubRequestFailedException().ErrorCode);
    }

    [Fact]
    public async Task APushWithNothingNew_RecordsThat()
    {
        GivenComparison(files: 0, truncated: false);

        await _handler.HandleAsync(Push(), null);

        await Recorded("NOTHING_TO_SUBMIT");
    }

    [Fact]
    public async Task AWorkspaceWithoutADefinition_IsNotAnError()
    {
        _buildService.SubmitAsync(default, default, default!)
            .ReturnsForAnyArgs<BuildSubmissionDto>(_ => throw new NotFoundException("MVP snapshot", _workspace.Id));

        await _handler.HandleAsync(Push(), null);

        await Recorded("NOT_FOUND");
    }

    [Fact]
    public async Task AGitHubFailureWhileComparing_IsNotAnError()
    {
        _app.CompareAsync(Installation, "Clinic", "Booking", "main", Commit).ThrowsAsync(new GitHubRequestFailedException());

        await _handler.HandleAsync(Push(), null);

        await NothingWasSubmitted();
    }

    // Anything else is a bug, not a refusal: it reaches the worker, which logs it as an error.
    [Fact]
    public async Task AnUnexpectedFailure_IsNotSwallowed()
    {
        _buildService.SubmitAsync(default, default, default!)
            .ReturnsForAnyArgs<BuildSubmissionDto>(_ => throw new InvalidOperationException("bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.HandleAsync(Push(), null));
    }

    private FeatureAssignment Held(Workspace workspace) => new()
    {
        WorkspaceId = workspace.Id,
        Workspace = workspace,
        FeatureId = Guid.NewGuid(),
        AssignedUserId = _developer.Id,
        AssignedUser = _developer,
        BranchName = FeatureBranch
    };

    private void GivenLatestSubmission(string headSha, BuildSubmissionStatus status) =>
        _submissions.GetLatestAsync(_workspace.Id, _assignment.FeatureId)
            .Returns(new BuildSubmission { HeadSha = headSha, Status = status, SubmittedByUserId = _developer.Id });

    private void GivenComparison(int files, bool truncated) =>
        _app.CompareAsync(Installation, "Clinic", "Booking", "main", Commit).Returns(new GitHubComparison(
            [], Enumerable.Range(0, files).Select(i => new ChangedFile($"src/file{i}.cs", "added", "+x")).ToList(), truncated));

    private Task Recorded(string code) =>
        _assignments.Received(1).RecordAutoSubmitIssueAsync(
            _assignment.Id, _developer.Id, code, Commit, Arg.Any<DateTime>());

    private Task NothingWasRecorded() =>
        _assignments.DidNotReceiveWithAnyArgs().RecordAutoSubmitIssueAsync(default, default, default!, default!, default);

    private Task NothingWasSubmitted() =>
        _buildService.DidNotReceiveWithAnyArgs().SubmitAsync(default, default, default!);

    private async Task NothingWasLookedUpOrSubmitted()
    {
        await _assignments.DidNotReceiveWithAnyArgs().GetHeldByBranchNameAsync(default!);
        await NothingWasSubmitted();
    }

    private static GitHubPushEvent Push(
        string gitRef = StagingRef, string after = Commit, bool deleted = false, long senderId = DeveloperGitHubId,
        string owner = "Clinic", string repo = "Booking", string defaultBranch = "main", long? installation = Installation,
        string? before = null) => new()
    {
        Ref = gitRef,
        Before = before,
        After = after,
        Deleted = deleted,
        Sender = new GitHubPushAccount { Id = senderId, Login = senderId == DeveloperGitHubId ? "octocat" : "someone" },
        Repository = new GitHubPushRepository
        {
            Name = repo, Owner = new GitHubPushAccount { Login = owner }, DefaultBranch = defaultBranch
        },
        Installation = installation is null ? null : new GitHubPushInstallation { Id = installation.Value }
    };
}
