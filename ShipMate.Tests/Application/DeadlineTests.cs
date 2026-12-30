using AutoMapper;
using NSubstitute;
using ShipMate.Application.DTOs.Workspaces;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// BE-3: the deadline at the first Lock is what the team promised. Moving it afterwards is counted and recorded, so the
// Ship Card can compare the two.
public class DeadlineTests
{
    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IWorkspaceAccessGuard _guard = TestGuard.Create();
    private readonly InMemoryAuditTrailRepository _audit = new();
    private readonly WorkspaceService _service;
    private readonly Guid _manager = Guid.NewGuid();
    private readonly DateTime _deadline = new(2026, 12, 31, 16, 59, 59, DateTimeKind.Utc);
    private readonly Workspace _workspace;

    public DeadlineTests()
    {
        _workspace = new Workspace { LaunchDeadline = _deadline };
        _guard.GetWorkspaceAsManagerAsync(_manager, _workspace.Id).Returns(_workspace);
        var mapper = Substitute.For<IMapper>();
        mapper.Map<WorkspaceDto>(Arg.Any<object>()).Returns(_ => new WorkspaceDto());

        _service = new WorkspaceService(
            _workspaces, Substitute.For<IWorkspaceMemberRepository>(), _guard,
            Substitute.For<IProductDefinitionRepository>(), Substitute.For<IUserRepository>(),
            Substitute.For<IGitHubConnectionRepository>(), Substitute.For<IGitHubOAuthService>(),
            Substitute.For<IGitHubAppService>(), Substitute.For<IEncryptionService>(), Substitute.For<IEmailSender>(),
            Substitute.For<IWorkspaceNotifier>(), new AuditTrail(_audit),
            Substitute.For<IFeatureAssignmentRepository>(), Substitute.For<IPlatformSettingsRepository>(), mapper,
            Substitute.For<IAuditTrailRepository>(), Substitute.For<IGitHubWebhookQueue>(), Substitute.For<IVerificationService>());
    }

    private Task MoveDeadlineTo(DateTime deadline) =>
        _service.UpdateAsync(_manager, _workspace.Id, new UpdateWorkspaceRequest { LaunchDeadline = deadline });

    private List<AuditTrailEntry> Changes() => _audit.Entries.Where(e => e.AuditType == AuditTypes.DeadlineChanged).ToList();

    [Fact]
    public async Task BeforeTheFirstLock_MovingTheDeadline_IsNotCounted()
    {
        await MoveDeadlineTo(_deadline.AddDays(7));

        Assert.Equal(_deadline.AddDays(7), _workspace.LaunchDeadline);
        Assert.Equal(0, _workspace.DeadlineChangeCount);
        Assert.Empty(Changes());
    }

    [Fact]
    public async Task AfterTheFirstLock_EveryMove_IsCountedAndRecorded()
    {
        _workspace.FirstLockedAt = DateTime.UtcNow.AddDays(-3);
        _workspace.LockedDeadline = _deadline;

        await MoveDeadlineTo(_deadline.AddDays(7));
        await MoveDeadlineTo(_deadline.AddDays(14));

        Assert.Equal(2, _workspace.DeadlineChangeCount);
        Assert.Equal(_deadline, _workspace.LockedDeadline);
        var changes = Changes();
        Assert.Equal(2, changes.Count);
        Assert.Equal(_manager, changes[0].ActorUserId);
        Assert.Contains("2027-01-07", changes[0].Payload);
        await _workspaces.Received(2).SaveChangesAsync();
    }

    [Fact]
    public async Task SendingTheSameDeadlineAgain_IsNotAChange()
    {
        _workspace.FirstLockedAt = DateTime.UtcNow.AddDays(-3);

        await MoveDeadlineTo(_deadline);
        await _service.UpdateAsync(_manager, _workspace.Id, new UpdateWorkspaceRequest { Name = "New name" });

        Assert.Equal(0, _workspace.DeadlineChangeCount);
        Assert.Empty(Changes());
    }
}
