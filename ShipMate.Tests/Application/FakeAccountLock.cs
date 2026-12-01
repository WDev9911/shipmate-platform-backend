using NSubstitute;
using ShipMate.Application.Interfaces.Repositories;

namespace ShipMate.Tests.Application;

/// <summary>Runs the work given to RunLockedAsync and tells whether that work is running now. It locks nothing.</summary>
public class FakeAccountLock(IUserRepository users)
{
    public bool Held { get; private set; }

    /// <summary>The work threw, so the real transaction would have undone everything it saved.</summary>
    public bool RolledBack { get; private set; }

    /// <summary>Needed once for each type the service under test returns from its locked work.</summary>
    public void Runs<T>() =>
        users.RunLockedAsync(Arg.Any<Guid>(), Arg.Any<Func<Task<T>>>())
            .Returns(call => RunAsync(call.Arg<Func<Task<T>>>()));

    private async Task<T> RunAsync<T>(Func<Task<T>> work)
    {
        Held = true;
        try
        {
            return await work();
        }
        catch
        {
            RolledBack = true;
            throw;
        }
        finally
        {
            Held = false;
        }
    }
}
