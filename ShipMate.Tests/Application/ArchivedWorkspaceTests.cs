using System.Reflection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ShipMate.Application.DTOs.Workspaces;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// BE-6: an archived workspace can only be read. Every change goes through the guard's check for a change; the list
// below names the few calls that don't, so a new write method that forgets the check fails here.
public class ArchivedWorkspaceTests
{
    private static readonly Type[] Services =
    [
        typeof(ProductDefinitionService), typeof(ProductDefinitionAnalysisService), typeof(FeatureReviewService),
        typeof(FeatureComplexityService), typeof(LockService), typeof(FeatureAssignmentService),
        typeof(FeatureChallengeService), typeof(BuildService), typeof(BuildApprovalService), typeof(DriftAlertService),
        typeof(DriftThresholdService), typeof(VerificationService), typeof(WorkspaceService),
        typeof(WorkspaceSetupService), typeof(NextBestActionService)
    ];

    // Reads, and the changes that only wind an archived workspace down: archiving it again, taking a member or the
    // repository off it, and turning down an invitation. Joining it is checked on its own below.
    private static readonly HashSet<string> StillAllowed =
    [
        "ProductDefinitionService.GetAsync", "ProductDefinitionService.GetReportAsync",
        "ProductDefinitionService.GetFeatureChangeHistoryAsync",
        "LockService.CheckAsync", "LockService.GetLatestSnapshotAsync",
        "FeatureAssignmentService.GetOverviewAsync",
        "FeatureChallengeService.GetAllAsync", "FeatureChallengeService.GetAsync",
        "BuildService.GetSubmissionAsync", "BuildService.GetSubmissionsAsync",
        "DriftAlertService.GetAllAsync",
        "DriftThresholdService.GetAsync",
        "VerificationService.GetAllAsync", "VerificationService.GetAsync",
        "WorkspaceService.GetByIdAsync", "WorkspaceService.GetMembersAsync", "WorkspaceService.GetAvailableGitHubReposAsync",
        "WorkspaceService.ArchiveAsync", "WorkspaceService.RemoveMemberAsync", "WorkspaceService.UnlinkGitHubRepoAsync",
        "WorkspaceService.DeclineInvitationAsync", "WorkspaceService.CancelInvitationAsync",
        "WorkspaceService.AcceptInvitationAsync",
        "WorkspaceSetupService.GetAsync",
        "NextBestActionService.GetAsync"
    ];

    public static IEnumerable<object[]> WorkspaceCalls() =>
        Services.SelectMany(service => service.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => typeof(Task).IsAssignableFrom(m.ReturnType))
            .Where(m => m.GetParameters() is [{ ParameterType: var a }, { ParameterType: var b }, ..] && a == typeof(Guid) && b == typeof(Guid))
            .Select(m => new object[] { service, m.Name }));

    [Theory]
    [MemberData(nameof(WorkspaceCalls))]
    public async Task OnAnArchivedWorkspace_OnlyReadsAndWindingDownAreLeft(Type serviceType, string methodName)
    {
        var name = $"{serviceType.Name}.{methodName}";
        var thrown = await CallOnAnArchivedWorkspaceAsync(serviceType, methodName);

        if (StillAllowed.Contains(name))
        {
            Assert.IsNotType<WorkspaceArchivedException>(thrown);
        }
        else
        {
            Assert.True(thrown is WorkspaceArchivedException, $"{name} changed an archived workspace (threw {thrown?.GetType().Name ?? "nothing"}).");
        }
    }

    [Fact]
    public void TheScan_FindsTheCallsItIsMeantFor()
    {
        var names = WorkspaceCalls().Select(c => $"{((Type)c[0]).Name}.{c[1]}").ToList();

        Assert.Contains("VerificationService.ReportNeedsFixAsync", names);
        Assert.Contains("WorkspaceService.UpdateAsync", names);
        Assert.Contains("FeatureReviewService.EditAsync", names);
        Assert.All(StillAllowed, n => Assert.Contains(n, names));
    }

    // A guard that lets everyone read and refuses every change, as the real one does on an archived workspace.
    private static IWorkspaceAccessGuard ArchivedGuard()
    {
        var archived = new Workspace { Status = WorkspaceStatus.Archived };
        var guard = Substitute.For<IWorkspaceAccessGuard>();
        guard.GetWorkspaceAsMemberAsync(default, default).ReturnsForAnyArgs(archived);
        guard.GetWorkspaceAsManagerAsync(default, default).ReturnsForAnyArgs(archived);
        guard.GetWritableWorkspaceAsMemberAsync(default, default).ThrowsAsyncForAnyArgs(new WorkspaceArchivedException());
        guard.GetWritableWorkspaceAsManagerAsync(default, default).ThrowsAsyncForAnyArgs(new WorkspaceArchivedException());
        return guard;
    }

    private static async Task<Exception?> CallOnAnArchivedWorkspaceAsync(Type serviceType, string methodName)
    {
        var constructor = serviceType.GetConstructors().Single();
        var service = constructor.Invoke(constructor.GetParameters()
            .Select(p => p.ParameterType == typeof(IWorkspaceAccessGuard)
                ? ArchivedGuard()
                : Substitute.For([p.ParameterType], []))
            .ToArray());
        var method = serviceType.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!;
        var arguments = method.GetParameters().Select(p => ArgumentFor(p.ParameterType)).ToArray();

        try
        {
            await (Task)method.Invoke(service, arguments)!;
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private static object? ArgumentFor(Type type) =>
        type == typeof(Guid) ? Guid.NewGuid()
        : type == typeof(string) ? "value"
        : type == typeof(CancellationToken) ? CancellationToken.None
        : Nullable.GetUnderlyingType(type) is not null ? null
        : type.IsValueType ? Activator.CreateInstance(type)
        : type.GetConstructor(Type.EmptyTypes) is not null ? Activator.CreateInstance(type)
        : null;

    // ---- the real guard ----

    private readonly IWorkspaceRepository _workspaces = Substitute.For<IWorkspaceRepository>();
    private readonly IWorkspaceMemberRepository _members = Substitute.For<IWorkspaceMemberRepository>();
    private readonly Workspace _workspace = new() { Status = WorkspaceStatus.Archived };
    private readonly Guid _manager = Guid.NewGuid();
    private readonly Guid _developer = Guid.NewGuid();
    private readonly WorkspaceAccessGuard _guard;

    public ArchivedWorkspaceTests()
    {
        _workspaces.GetByIdAsync(_workspace.Id).Returns(_workspace);
        Member(_manager, WorkspaceMemberRole.Manager);
        Member(_developer, WorkspaceMemberRole.Developer);
        _guard = new WorkspaceAccessGuard(_workspaces, _members);
    }

    private void Member(Guid userId, WorkspaceMemberRole role) =>
        _members.GetByWorkspaceAndUserIdAsync(_workspace.Id, userId).Returns(new WorkspaceMember
        {
            WorkspaceId = _workspace.Id, UserId = userId, Role = role, Status = WorkspaceMemberStatus.Active,
            User = new User { Id = userId, Role = UserRole.Developer }
        });

    [Fact]
    public async Task TheGuard_LetsMembersRead_ButRefusesEveryChange()
    {
        Assert.Same(_workspace, await _guard.GetWorkspaceAsMemberAsync(_developer, _workspace.Id));
        Assert.Same(_workspace, await _guard.GetWorkspaceAsManagerAsync(_manager, _workspace.Id));

        var refused = await Assert.ThrowsAsync<WorkspaceArchivedException>(
            () => _guard.GetWritableWorkspaceAsMemberAsync(_developer, _workspace.Id));
        await Assert.ThrowsAsync<WorkspaceArchivedException>(() => _guard.GetWritableWorkspaceAsManagerAsync(_manager, _workspace.Id));
        Assert.Equal(409, refused.StatusCode);
        Assert.Equal("WORKSPACE_ARCHIVED", refused.ErrorCode);
    }

    [Fact]
    public async Task TheGuard_OnAnActiveWorkspace_LetsChangesThrough()
    {
        _workspace.Status = WorkspaceStatus.Active;

        Assert.Same(_workspace, await _guard.GetWritableWorkspaceAsMemberAsync(_developer, _workspace.Id));
        Assert.Same(_workspace, await _guard.GetWritableWorkspaceAsManagerAsync(_manager, _workspace.Id));
    }

    // Access comes first: an outsider can't tell an archived workspace from one that doesn't exist, and a Developer
    // asking for a Manager's change hears about their role.
    [Fact]
    public async Task TheGuard_ChecksAccessBeforeArchiving()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _guard.GetWritableWorkspaceAsMemberAsync(Guid.NewGuid(), _workspace.Id));
        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(
            () => _guard.GetWritableWorkspaceAsManagerAsync(_developer, _workspace.Id));
    }

    // ---- joining ----

    [Fact]
    public async Task AcceptingAnInvitation_ToAnArchivedWorkspace_IsRefused()
    {
        var invited = Guid.NewGuid();
        _members.GetByWorkspaceAndUserIdAsync(_workspace.Id, invited).Returns(new WorkspaceMember
        {
            WorkspaceId = _workspace.Id, UserId = invited, Status = WorkspaceMemberStatus.Invited,
            User = new User { Id = invited, GitHubUsername = "an" }
        });
        var github = Substitute.For<IGitHubAppService>();
        var service = new WorkspaceService(
            _workspaces, _members, _guard, Substitute.For<IProductDefinitionRepository>(), Substitute.For<IUserRepository>(),
            Substitute.For<IGitHubConnectionRepository>(), Substitute.For<IGitHubOAuthService>(), github,
            Substitute.For<IEncryptionService>(), Substitute.For<IEmailSender>(), Substitute.For<IWorkspaceNotifier>(),
            Substitute.For<IAuditTrail>(), Substitute.For<IFeatureAssignmentRepository>(),
            Substitute.For<IPlatformSettingsRepository>(), Substitute.For<AutoMapper.IMapper>(),
            Substitute.For<IAuditTrailRepository>(), Substitute.For<IGitHubWebhookQueue>(), Substitute.For<IVerificationService>());

        await Assert.ThrowsAsync<WorkspaceArchivedException>(() =>
            service.AcceptInvitationAsync(invited, _workspace.Id, new AcceptInvitationRequest { SkillLevel = 3 }));

        await _workspaces.DidNotReceive().SaveChangesAsync();
        await github.DidNotReceiveWithAnyArgs().InviteCollaboratorAsync(default, default!, default!, default!);
    }
}
