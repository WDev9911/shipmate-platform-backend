using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Infrastructure.Services;

namespace ShipMate.Tests.Infrastructure;

public class GitHubWebhookWorkerTests
{
    [Fact]
    public async Task APushThatFails_DoesNotStopTheNextOne()
    {
        var handled = new List<string?>();
        var secondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = Substitute.For<IGitHubPushHandler>();
        handler.HandleAsync(Arg.Any<GitHubPushEvent>(), Arg.Any<string?>()).Returns(call =>
        {
            var deliveryId = call.ArgAt<string?>(1);
            handled.Add(deliveryId);
            if (deliveryId == "broken")
            {
                throw new InvalidOperationException("bug");
            }

            secondDone.SetResult();
            return Task.CompletedTask;
        });
        using var services = new ServiceCollection().AddScoped(_ => handler).BuildServiceProvider();
        var queue = new GitHubWebhookQueue();
        var worker = new GitHubWebhookWorker(queue, services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<GitHubWebhookWorker>.Instance);
        queue.Enqueue(Push(), "broken");
        queue.Enqueue(Push(), "fine");

        await worker.StartAsync(CancellationToken.None);
        await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(["broken", "fine"], handled);
    }

    // One unit of work per push: what a failed submit left in its context is not saved with the next one.
    [Fact]
    public async Task EachPush_IsHandledInItsOwnScope()
    {
        var scopes = 0;
        var handler = Substitute.For<IGitHubPushHandler>();
        using var services = new ServiceCollection()
            .AddScoped(_ =>
            {
                scopes++;
                return handler;
            })
            .BuildServiceProvider();
        var worker = new GitHubWebhookWorker(new GitHubWebhookQueue(), services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<GitHubWebhookWorker>.Instance);

        await worker.HandleAsync(new QueuedPush(Push(), "one"));
        await worker.HandleAsync(new QueuedPush(Push(), "two"));

        Assert.Equal(2, scopes);
        await handler.Received(1).HandleAsync(Arg.Any<GitHubPushEvent>(), "one");
        await handler.Received(1).HandleAsync(Arg.Any<GitHubPushEvent>(), "two");
    }

    [Fact]
    public async Task AMainCheck_IsRunByTheMainBranchService()
    {
        var checks = Substitute.For<IMainBranchCheckService>();
        var pushes = Substitute.For<IGitHubPushHandler>();
        using var services = new ServiceCollection().AddScoped(_ => checks).AddScoped(_ => pushes).BuildServiceProvider();
        var worker = new GitHubWebhookWorker(new GitHubWebhookQueue(), services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<GitHubWebhookWorker>.Instance);
        var check = new MainCheck(Guid.NewGuid());

        await worker.HandleAsync(new QueuedMainCheck(check));

        await checks.Received(1).CheckAsync(check);
        await pushes.DidNotReceiveWithAnyArgs().HandleAsync(default!, default);
    }

    [Fact]
    public async Task AFailedMainCheck_DoesNotStopTheWorker()
    {
        var checks = Substitute.For<IMainBranchCheckService>();
        checks.CheckAsync(Arg.Any<MainCheck>()).Returns(_ => throw new InvalidOperationException("bug"));
        using var services = new ServiceCollection().AddScoped(_ => checks).BuildServiceProvider();
        var worker = new GitHubWebhookWorker(new GitHubWebhookQueue(), services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<GitHubWebhookWorker>.Instance);

        var error = await Record.ExceptionAsync(() => worker.HandleAsync(new QueuedMainCheck(new MainCheck(Guid.NewGuid()))));

        Assert.Null(error);
    }

    private static GitHubPushEvent Push() => new()
    {
        Ref = "refs/heads/staging/x-octocat",
        After = "6113728f27ae82c7b1a177c8d03f9e96e0adf246",
        Sender = new GitHubPushAccount { Id = 1, Login = "octocat" },
        Repository = new GitHubPushRepository { Name = "demo-app", Owner = new GitHubPushAccount { Login = "acme" } }
    };
}
