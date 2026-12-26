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
        _service = new MainBranchCheckService(_workspaces, _detector, NullLogger<MainBranchCheckService>.Instance);
        _workspaces.GetByIdAsync(_workspace.Id).Returns(_workspace);
    }

    private Task<MainCheck?> Check() => _service.CheckAsync(new MainCheck(_workspace.Id));

    [Fact]
    public async Task AWatchedWorkspace_IsChecked_AndWhatWasFoundIsSaved()
    {
        await Check();

        Received.InOrder(() =>
        {
            _detector.CheckMainAsync(_workspace, new MainCheck(_workspace.Id));
            _workspaces.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task ACheckThatMustWait_IsHandedBack_AndWhatItChangedIsStillSaved()
    {
        var again = new MainCheck(_workspace.Id, IsRetry: true, HeadSha: new string('b', 40));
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

    private async Task NothingWasChecked()
    {
        await _detector.DidNotReceiveWithAnyArgs().CheckMainAsync(default!, default!);
        await _workspaces.DidNotReceive().SaveChangesAsync();
    }
}
