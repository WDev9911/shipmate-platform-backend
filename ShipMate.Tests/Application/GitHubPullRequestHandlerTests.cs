using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using ShipMate.Application.DTOs.Build;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;

namespace ShipMate.Tests.Application;

public class GitHubPullRequestHandlerTests
{
    private readonly IMainBranchCheckService _mainChecks = Substitute.For<IMainBranchCheckService>();
    private readonly GitHubPullRequestHandler _handler;

    public GitHubPullRequestHandlerTests()
    {
        _handler = new GitHubPullRequestHandler(_mainChecks, NullLogger<GitHubPullRequestHandler>.Instance);
    }

    [Fact]
    public async Task APullRequestMergedIntoTheDefaultBranch_QueuesItsCheck()
    {
        await _handler.HandleAsync(PullRequest(), "delivery-1");

        await _mainChecks.Received(1).QueueForRepositoryAsync(4242, "Clinic", "Booking", MainCheckTrigger.PullRequest);
    }

    [Fact]
    public async Task APullRequestClosedWithoutMerging_QueuesNothing()
    {
        await _handler.HandleAsync(PullRequest(merged: false), null);

        await NothingWasQueued();
    }

    [Fact]
    public async Task APullRequestMergedIntoAnotherBranch_QueuesNothing()
    {
        await _handler.HandleAsync(PullRequest(baseRef: "release/1.0"), null);

        await NothingWasQueued();
    }

    [Theory]
    [InlineData("opened")]
    [InlineData("synchronize")]
    [InlineData("reopened")]
    public async Task APullRequestThatIsNotClosed_QueuesNothing(string action)
    {
        await _handler.HandleAsync(PullRequest(action: action), null);

        await NothingWasQueued();
    }

    private Task NothingWasQueued() =>
        _mainChecks.DidNotReceiveWithAnyArgs().QueueForRepositoryAsync(default, default!, default!, default, default);

    private static GitHubPullRequestEvent PullRequest(string action = "closed", bool merged = true, string baseRef = "main") => new()
    {
        Action = action,
        PullRequest = new GitHubPullRequest { Number = 7, Merged = merged, Base = new GitHubPullRequestBase { Ref = baseRef } },
        Repository = new GitHubPushRepository
        {
            Name = "Booking", Owner = new GitHubPushAccount { Login = "Clinic" }, DefaultBranch = "main"
        },
        Installation = new GitHubPushInstallation { Id = 4242 }
    };
}
