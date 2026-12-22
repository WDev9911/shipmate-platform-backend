using NSubstitute;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.Tests;

internal static class TestGuard
{
    /// <summary>
    /// A guard substitute whose checks for a change answer like the plain ones: a test sets up who may do what once,
    /// with GetWorkspaceAsMemberAsync and GetWorkspaceAsManagerAsync. What archiving blocks is tested on the real guard.
    /// </summary>
    public static IWorkspaceAccessGuard Create()
    {
        var guard = Substitute.For<IWorkspaceAccessGuard>();
        guard.GetWritableWorkspaceAsMemberAsync(default, default)
            .ReturnsForAnyArgs(call => guard.GetWorkspaceAsMemberAsync(call.ArgAt<Guid>(0), call.ArgAt<Guid>(1)));
        guard.GetWritableWorkspaceAsManagerAsync(default, default)
            .ReturnsForAnyArgs(call => guard.GetWorkspaceAsManagerAsync(call.ArgAt<Guid>(0), call.ArgAt<Guid>(1)));
        return guard;
    }
}
