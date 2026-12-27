using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

public class MainBranchCheckServiceTests
{
    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IDirectPushDetector _detector = Substitute.For<IDirectPushDetector>();
    private readonly IGitHubWebhookQueue _queue = Substitute.For<IGitHubWebhookQueue>();
    private readonly MainBranchCheckService _service;
    private readonly Workspace _workspace = new()
    {
        GitHubRepoOwner = "clinic",
        GitHubRepoName = "booking",
        GitHubInstallationId = 4242,
        FirstLockedAt = DateTime.UtcNow.AddDays(-3)
    };

    public MainBranchCheckServiceTests()
    {
        _service = new MainBranchCheckService(_workspaces, _detector, _queue, NullLogger<MainBranchCheckService>.Instance);
        _workspaces.GetByIdAsync(_workspace.Id).Returns(_workspace);
        _workspaces.GetCurrentAsync(_workspace.Id).Returns(_workspace);
    }

    [Fact]
    public async Task ARepositoryChangedDuringTheCheck_KeepsNothingOfIt()
    {
        _workspaces.GetCurrentAsync(_workspace.Id).Returns(new Workspace
        {
            GitHubRepoOwner = "clinic", GitHubRepoName = "another", GitHubInstallationId = 4242
        });

        Assert.Null(await Check());
        await _workspaces.DidNotReceive().SaveChangesAsync();
    }

    private Task<MainCheck?> Check() => _service.CheckAsync(new MainCheck(_workspace.Id, MainCheckTrigger.Submit));

    [Fact]
    public async Task AWatchedWorkspace_IsChecked_AndWhatWasFoundIsSaved()
    {
        await Check();

        Received.InOrder(() =>
        {
            _detector.CheckMainAsync(_workspace, new MainCheck(_workspace.Id, MainCheckTrigger.Submit));
            _workspaces.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task ACheckThatMustWait_IsHandedBack_AndWhatItChangedIsStillSaved()
    {
        var again = new MainCheck(_workspace.Id, MainCheckTrigger.Submit, IsRetry: true, HeadSha: new string('b', 40));
        _detector.CheckMainAsync(_workspace, Arg.Any<MainCheck>()).Returns(again);

        Assert.Equal(again, await Check());
        await _workspaces.Received(1).SaveChangesAsync();
    }

    [Fact]
    public async Task ACheckThatIsDone_HandsNothingBack()
    {
        _detector.CheckMainAsync(_workspace, Arg.Any<MainCheck>()).Returns((MainCheck?)null);

        Assert.Null(await Check());
    }

    [Fact]
    public async Task AWorkspaceThatNoLongerExists_IsNotChecked()
    {
        _workspaces.GetByIdAsync(_workspace.Id).Returns((Workspace?)null);

        await Check();

        await NothingWasChecked();
    }

    // Before the first Lock there is no scope: pushing straight to the main branch is how a project starts.
    [Fact]
    public async Task AWorkspaceNeverLocked_IsNotChecked()
    {
        _workspace.FirstLockedAt = null;

        await Check();

        await NothingWasChecked();
    }

    [Fact]
    public async Task AnArchivedWorkspace_IsNotChecked()
    {
        _workspace.Status = WorkspaceStatus.Archived;

        await Check();

        await NothingWasChecked();
    }

    // The App is gone: GitHub can't be asked, and the submit reports the suspension.
    [Fact]
    public async Task ASuspendedWorkspace_IsNotChecked()
    {
        _workspace.GovernanceSuspendedAt = DateTime.UtcNow;

        await Check();

        await NothingWasChecked();
    }

    // Unlinked after the check was queued.
    [Fact]
    public async Task AWorkspaceWithoutARepository_IsNotChecked()
    {
        _workspace.GitHubInstallationId = null;
        _workspace.GitHubRepoOwner = null;
        _workspace.GitHubRepoName = null;

        await Check();

        await NothingWasChecked();
    }

    // The bookmark didn't move, so the next check covers the same commits.
    [Fact]
    public async Task AThresholdChangedInTheSameMoment_IsNotAnError()
    {
        _workspaces.SaveChangesAsync().Returns<bool>(_ => throw new ThresholdChangeConflictException());

        await Check();

        await _detector.Received(1).CheckMainAsync(_workspace, Arg.Any<MainCheck>());
    }

    // ---- what GitHub reported ----

    // Nothing stops two workspaces from linking the same repository; each has a bookmark of its own.
    [Fact]
    public async Task APushToARepository_QueuesACheckForEveryWatchedWorkspaceLinkedToIt()
    {
        var twin = new Workspace { FirstLockedAt = DateTime.UtcNow };
        var archived = new Workspace { FirstLockedAt = DateTime.UtcNow, Status = WorkspaceStatus.Archived };
        var neverLocked = new Workspace();
        var suspended = new Workspace { FirstLockedAt = DateTime.UtcNow, GovernanceSuspendedAt = DateTime.UtcNow };
        foreach (var other in new[] { twin, archived, neverLocked, suspended })
        {
            other.GitHubRepoOwner = "clinic";
            other.GitHubRepoName = "booking";
            other.GitHubInstallationId = 4242;
        }

        _workspaces.GetByRepoAsync(4242, "Clinic", "Booking").Returns([_workspace, twin, archived, neverLocked, suspended]);

        var queued = await _service.QueueForRepositoryAsync(4242, "Clinic", "Booking", MainCheckTrigger.Push, "before-sha");

        Assert.Equal(2, queued);
        _queue.Received(1).Enqueue(new MainCheck(_workspace.Id, MainCheckTrigger.Push, "before-sha"));
        _queue.Received(1).Enqueue(new MainCheck(twin.Id, MainCheckTrigger.Push, "before-sha"));
        _queue.Received(2).Enqueue(Arg.Any<MainCheck>());
    }

    [Fact]
    public async Task ARepositoryNoWorkspaceIsLinkedTo_QueuesNothing()
    {
        _workspaces.GetByRepoAsync(4242, "someone", "else").Returns([]);

        Assert.Equal(0, await _service.QueueForRepositoryAsync(4242, "someone", "else", MainCheckTrigger.PullRequest));

        _queue.DidNotReceive().Enqueue(Arg.Any<MainCheck>());
    }

    // A delivery to anything but the App's webhook doesn't say which installation it came through.
    [Fact]
    public async Task AnEventWithoutAnInstallation_QueuesNothing()
    {
        Assert.Equal(0, await _service.QueueForRepositoryAsync(null, "clinic", "booking", MainCheckTrigger.Push));

        await _workspaces.DidNotReceiveWithAnyArgs().GetByRepoAsync(default, default!, default!);
    }

    private async Task NothingWasChecked()
    {
        await _detector.DidNotReceiveWithAnyArgs().CheckMainAsync(default!, default!);
        await _workspaces.DidNotReceive().SaveChangesAsync();
    }
}
