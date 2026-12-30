using AutoMapper;
using NSubstitute;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// BE-7: a Manager takes back an invitation nobody has answered yet.
public class CancelInvitationTests
{
    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IWorkspaceMemberRepository _members = Substitute.For<IWorkspaceMemberRepository>();
    private readonly IWorkspaceAccessGuard _guard = TestGuard.Create();
    private readonly WorkspaceService _service;
    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly Guid _manager = Guid.NewGuid();
    private readonly Guid _developer = Guid.NewGuid();

    public CancelInvitationTests()
    {
        _guard.GetWorkspaceAsManagerAsync(_manager, _workspaceId).Returns(new Workspace { Id = _workspaceId });
        _guard.GetWorkspaceAsManagerAsync(_developer, _workspaceId)
            .Returns<Workspace>(_ => throw new WorkspacePermissionDeniedException());

        _service = new WorkspaceService(
            _workspaces, _members, _guard, Substitute.For<IProductDefinitionRepository>(), Substitute.For<IUserRepository>(),
            Substitute.For<IGitHubConnectionRepository>(), Substitute.For<IGitHubOAuthService>(), Substitute.For<IGitHubAppService>(),
            Substitute.For<IEncryptionService>(), Substitute.For<IEmailSender>(), Substitute.For<IWorkspaceNotifier>(),
            Substitute.For<IAuditTrail>(), Substitute.For<IFeatureAssignmentRepository>(),
            Substitute.For<IPlatformSettingsRepository>(), Substitute.For<IMapper>(),
            Substitute.For<IAuditTrailRepository>(), Substitute.For<IGitHubWebhookQueue>(), Substitute.For<IVerificationService>());
    }

    private WorkspaceMember Row(WorkspaceMemberStatus status)
    {
        var row = new WorkspaceMember { WorkspaceId = _workspaceId, UserId = Guid.NewGuid(), Status = status };
        _members.GetByIdAsync(_workspaceId, row.Id).Returns(row);
        return row;
    }

    [Fact]
    public async Task APendingInvitation_IsTakenBack_AndThePersonCanBeInvitedAgainLater()
    {
        var invitation = Row(WorkspaceMemberStatus.Invited);

        await _service.CancelInvitationAsync(_manager, _workspaceId, invitation.Id);

        Assert.Equal(WorkspaceMemberStatus.Removed, invitation.Status);
        Assert.NotNull(invitation.UpdatedAt);
        _members.Received(1).Update(invitation);
        await _workspaces.Received(1).SaveChangesAsync();
    }

    [Theory]
    [InlineData(WorkspaceMemberStatus.Active)]
    [InlineData(WorkspaceMemberStatus.Removed)]
    public async Task AnInvitationAlreadyAnswered_IsNotPending(WorkspaceMemberStatus status)
    {
        var row = Row(status);

        var refused = await Assert.ThrowsAsync<InvitationNotPendingException>(
            () => _service.CancelInvitationAsync(_manager, _workspaceId, row.Id));

        Assert.Equal(409, refused.StatusCode);
        Assert.Equal(status, row.Status);
        await _workspaces.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task AnUnknownInvitation_IsNotFound() =>
        await Assert.ThrowsAsync<NotFoundException>(() => _service.CancelInvitationAsync(_manager, _workspaceId, Guid.NewGuid()));

    [Fact]
    public async Task OnlyAManager_Cancels()
    {
        var invitation = Row(WorkspaceMemberStatus.Invited);

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(
            () => _service.CancelInvitationAsync(_developer, _workspaceId, invitation.Id));

        Assert.Equal(WorkspaceMemberStatus.Invited, invitation.Status);
    }
}
