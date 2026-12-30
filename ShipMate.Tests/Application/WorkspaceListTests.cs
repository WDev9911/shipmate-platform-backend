using System.Text.Json;
using System.Text.Json.Serialization;
using AutoMapper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.DTOs.Verify;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Mappings;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

public class WorkspaceListTests
{
    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IMapper _mapper =
        new MapperConfiguration(cfg => cfg.AddProfile<WorkspaceProfile>(), NullLoggerFactory.Instance).CreateMapper();
    private readonly Guid _me = Guid.NewGuid();
    private readonly WorkspaceService _service;
    private readonly IVerificationService _verification = Substitute.For<IVerificationService>();

    public WorkspaceListTests()
    {
        _workspaces.GetStageFactsAsync(default!).ReturnsForAnyArgs([]);
        _workspaces.GetReadyForLockIdsAsync(default!).ReturnsForAnyArgs([]);

        _service = new WorkspaceService(
            _workspaces, Substitute.For<IWorkspaceMemberRepository>(), Substitute.For<IWorkspaceAccessGuard>(),
            Substitute.For<IProductDefinitionRepository>(), Substitute.For<IUserRepository>(),
            Substitute.For<IGitHubConnectionRepository>(), Substitute.For<IGitHubOAuthService>(),
            Substitute.For<IGitHubAppService>(), Substitute.For<IEncryptionService>(), Substitute.For<IEmailSender>(),
            Substitute.For<IWorkspaceNotifier>(), Substitute.For<IAuditTrail>(),
            Substitute.For<IFeatureAssignmentRepository>(), Substitute.For<IPlatformSettingsRepository>(), _mapper,
            Substitute.For<IAuditTrailRepository>(), Substitute.For<IGitHubWebhookQueue>(), _verification);
    }

    [Fact]
    public async Task MyWorkspaces_SayWhatTheCallerIsInEachOne()
    {
        var mine = new Workspace { Name = "Mine" };
        var theirs = new Workspace { Name = "Theirs" };
        _workspaces.GetByMemberUserIdAsync(_me).Returns(
        [
            new MemberWorkspace(mine, WorkspaceMemberRole.Manager),
            new MemberWorkspace(theirs, WorkspaceMemberRole.Developer)
        ]);

        var list = await _service.GetMyWorkspacesAsync(_me);

        Assert.Equal([mine.Id, theirs.Id], list.Select(w => w.Id));
        Assert.Equal([WorkspaceMemberRole.Manager, WorkspaceMemberRole.Developer], list.Select(w => w.MyRole));
        // What the API sends: the same words GET members uses.
        var json = JsonSerializer.Serialize(list, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        });
        Assert.Contains("\"myRole\":\"Manager\"", json);
    }

    [Theory]
    [InlineData(false, WorkspaceStage.Define)]
    [InlineData(true, WorkspaceStage.Lock)]
    public async Task BeforeTheFirstLock_TheStageFollowsTheDefinition(bool readyForLock, WorkspaceStage expected)
    {
        var workspace = OneWorkspace();
        _workspaces.GetReadyForLockIdsAsync(default!).ReturnsForAnyArgs(readyForLock ? [workspace.Id] : []);

        var row = Assert.Single(await _service.GetMyWorkspacesAsync(_me));

        Assert.Equal(expected, row.CurrentStage);
        Assert.Null(row.LockedFeatures);
        Assert.Null(row.ApprovedFeatures);
    }

    // "Approved" is the newest submission of each locked feature; "Analyzing" after an approval sends it back to Build.
    [Theory]
    [InlineData(false, false, "", WorkspaceStage.Build, 0)]
    [InlineData(false, false, "Approved,-", WorkspaceStage.Build, 1)]
    [InlineData(false, false, "Approved,Analyzing", WorkspaceStage.Build, 1)]
    [InlineData(false, false, "Approved,Approved", WorkspaceStage.Verify, 2)]
    [InlineData(false, true, "Approved,Approved", WorkspaceStage.Ship, 2)]
    [InlineData(true, false, "Approved,Analyzing", WorkspaceStage.Ship, 1)]
    public async Task AfterTheLock_TheStageFollowsTheBuildAndTheChecklist(
        bool shipped, bool verified, string newest, WorkspaceStage expected, int approved)
    {
        var workspace = OneWorkspace();
        List<BuildSubmissionStatus?> statuses = newest.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s == "-" ? (BuildSubmissionStatus?)null : Enum.Parse<BuildSubmissionStatus>(s))
            .ToList();
        _workspaces.GetStageFactsAsync(default!).ReturnsForAnyArgs([new WorkspaceStageFacts(workspace.Id, 3, shipped, statuses)]);
        _verification.GetReadinessAsync(workspace.Id, 3)
            .Returns(new VerificationReadiness(true, verified, [], null, Guid.NewGuid()));

        var row = Assert.Single(await _service.GetMyWorkspacesAsync(_me));

        Assert.Equal(expected, row.CurrentStage);
        Assert.Equal(statuses.Count, row.LockedFeatures);
        Assert.Equal(approved, row.ApprovedFeatures);
        // The checklist costs several queries, so it is asked only when the answer depends on it.
        var needed = !shipped && statuses.Count > 0 && approved == statuses.Count;
        await _verification.Received(needed ? 1 : 0).GetReadinessAsync(Arg.Any<Guid>(), Arg.Any<int>());
    }

    private Workspace OneWorkspace()
    {
        var workspace = new Workspace { Name = "W" };
        _workspaces.GetByMemberUserIdAsync(_me).Returns([new MemberWorkspace(workspace, WorkspaceMemberRole.Manager)]);
        return workspace;
    }

    // A declined invitation is reused for the next one: the date shown is that of the new invitation.
    [Theory]
    [InlineData(null, 1)]
    [InlineData(5, 5)]
    public void Invitation_IsDatedByTheLatestInvite(int? reinvitedOn, int shownDay)
    {
        var member = new WorkspaceMember
        {
            CreatedAt = new DateTime(2026, 12, 1),
            UpdatedAt = reinvitedOn is { } day ? new DateTime(2026, 12, day) : null,
            Workspace = new Workspace { Name = "W" }
        };

        var invitation = _mapper.Map<ShipMate.Application.DTOs.Workspaces.WorkspaceInvitationDto>(member);

        Assert.Equal(new DateTime(2026, 12, shownDay), invitation.InvitedAt);
    }
}
