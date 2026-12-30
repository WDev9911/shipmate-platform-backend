using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ShipMate.Application.Ai;
using ShipMate.Application.Ai.Verify;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;
using ShipMate.Infrastructure.Services;

namespace ShipMate.Tests.Application;

public class VerificationCategorizationTests
{
    private readonly IVerificationChecklistRepository _checklists = Substitute.For<IVerificationChecklistRepository>();
    private readonly IShipCardRepository _cards = Substitute.For<IShipCardRepository>();
    private readonly IAiGateway _ai = Substitute.For<IAiGateway>();
    private readonly VerificationCategorizationService _service;

    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly SnapshotFeature _booking = Feature("Book a visit");
    private readonly SnapshotFeature _prices = Feature("Price list");
    private readonly VerificationChecklist _checklist;
    private AiJsonRequest? _asked;

    private readonly IWorkspaceNotifier _notifier = Substitute.For<IWorkspaceNotifier>();

    public VerificationCategorizationTests()
    {
        _service = new VerificationCategorizationService(_checklists, _cards, _ai, _notifier);

        var snapshot = new MvpSnapshot { WorkspaceId = _workspaceId, Version = 2 };
        snapshot.Features.Add(_prices);
        snapshot.Features.Add(_booking);
        _checklist = VerificationChecklist.CreateFor(snapshot);
        _checklist.MvpSnapshot = snapshot;

        _checklists.GetByVersionAsync(_workspaceId, 2).Returns(_checklist);
        _checklists.GetCurrentByVersionAsync(_workspaceId, 2).Returns(_checklist);
        _checklists.GetLatestVersionAsync(_workspaceId).Returns(2);
        Answers("""{"placements":[{"ref":2,"check":"basic_crud","reason":"A list kept by the staff"}]}""");
    }

    private static SnapshotFeature Feature(string name) =>
        new() { FeatureId = Guid.NewGuid(), Name = name, Description = name + " for patients", Complexity = 2 };

    private void Answers(string json) =>
        _ai.GenerateJsonAsync(Arg.Do<AiJsonRequest>(r => _asked = r), Arg.Any<CancellationToken>())
            .Returns(new AiJsonResponse { Json = json, Model = "m" });

    private Task<IReadOnlyList<AiPlacement>> Propose() => _service.ProposeAsync(_workspaceId, 2, CancellationToken.None);

    // ---- what is asked and what is taken from the answer ----

    [Fact]
    public async Task Propose_SendsTheFeaturesByNumber_AndMapsTheAnswerBack()
    {
        var placements = await Propose();

        // Features go in name order, so number 2 is the price list.
        var placement = Assert.Single(placements);
        Assert.Equal(new AiPlacement(_prices.FeatureId, VerificationItemKeys.BasicCrud, "A list kept by the staff"), placement);
        Assert.Equal(AiCallPurpose.VerifyCategory, _asked!.Purpose);
        Assert.Contains("\"ref\":1,\"name\":\"Book a visit\"", _asked.UserPrompt);
        Assert.DoesNotContain(_booking.FeatureId.ToString(), _asked.UserPrompt);
    }

    [Fact]
    public async Task Propose_DropsUnknownNumbersAndChecks_AndKeepsTheFirstAnswerForAFeature()
    {
        Answers("""
            {"placements":[
              {"ref":0,"check":"basic_crud","reason":"r"},
              {"ref":3,"check":"basic_crud","reason":"r"},
              {"ref":1,"check":"deploys_on_friday","reason":"r"},
              {"ref":2,"check":"error_handling","reason":"first"},
              {"ref":2,"check":"basic_crud","reason":"second"}
            ]}
            """);

        var placement = Assert.Single(await Propose());

        Assert.Equal((_prices.FeatureId, "first"), (placement.FeatureId, placement.Reason));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public async Task Propose_AnAnswerThatCannotBeRead_IsRefused(string json)
    {
        Answers(json);

        await Assert.ThrowsAsync<AiOutputInvalidException>(Propose);
    }

    [Fact]
    public void TheSchema_AllowsExactlyTheFiveChecks()
    {
        var schema = JsonNode.Parse(AiResources.ReadText(VerificationCategoryClient.SchemaFile))!;
        var allowed = schema["properties"]!["placements"]!["items"]!["properties"]!["check"]!["enum"]!
            .Deserialize<List<string>>();

        Assert.Equal(VerificationItemKeys.All, allowed);
    }

    [Fact]
    public async Task Propose_AsksNothing_WhenEveryFeatureIsAlreadySorted()
    {
        var context = new VerificationContext(
            new HashSet<Guid>(), new HashSet<Guid>(), new Dictionary<Guid, FeatureBuildFact>());
        _checklist.MoveFeature(_booking.FeatureId, VerificationItemKeys.MainUserJourney, DateTime.UtcNow, context);
        _checklist.MoveFeature(_prices.FeatureId, VerificationItemKeys.BasicCrud, DateTime.UtcNow, context);

        Assert.Empty(await Propose());
        Assert.Empty(_ai.ReceivedCalls());
    }

    [Theory]
    [InlineData(true, 2)] // shipped
    [InlineData(false, 3)] // replaced by a newer version
    public async Task AListThatTakesNoMoreChanges_IsNeitherAskedAboutNorChanged(bool shipped, int latest)
    {
        _cards.ExistsAsync(_workspaceId, 2).Returns(shipped);
        _checklists.GetLatestVersionAsync(_workspaceId).Returns(latest);

        Assert.Empty(await Propose());
        await _service.ApplyAsync(_workspaceId, 2,
            [new AiPlacement(_prices.FeatureId, VerificationItemKeys.BasicCrud, "r")]);

        Assert.Empty(_ai.ReceivedCalls());
        await _checklists.DidNotReceive().SaveChangesAsync();
    }

    [Fact]
    public async Task Apply_SavesWhatWasTaken_AndNothingElse()
    {
        await _service.ApplyAsync(_workspaceId, 2, [new AiPlacement(Guid.NewGuid(), VerificationItemKeys.BasicCrud, "r")]);
        await _checklists.DidNotReceive().SaveChangesAsync();
        await _notifier.DidNotReceiveWithAnyArgs().PublishAsync(default, default!, default!);

        await _service.ApplyAsync(_workspaceId, 2, [new AiPlacement(_prices.FeatureId, VerificationItemKeys.BasicCrud, "r")]);
        await _checklists.Received(1).SaveChangesAsync();
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.VerificationUpdated, Arg.Any<object>());
    }

    // ---- the worker ----

    private static (VerificationCategorizationWorker Worker, IVerificationCategorizationService Service) Worker()
    {
        var service = Substitute.For<IVerificationCategorizationService>();
        service.ProposeAsync(default, default, default).ReturnsForAnyArgs(
            [new AiPlacement(Guid.NewGuid(), VerificationItemKeys.BasicCrud, "r")]);
        var provider = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();

        return (new VerificationCategorizationWorker(
            new VerificationCategorizationQueue(), provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<VerificationCategorizationWorker>.Instance), service);
    }

    private Task Run(VerificationCategorizationWorker worker) =>
        worker.SortAsync(new QueuedCategorization(_workspaceId, 2), CancellationToken.None);

    [Theory]
    [InlineData(1, 2)] // one clash: applied again
    [InlineData(2, 2)] // two clashes: given up
    public async Task Worker_AppliesOnceMore_WhenSomeoneChangedTheListAtTheSameTime(int clashes, int tries)
    {
        var (worker, service) = Worker();
        var calls = 0;
        service.ApplyAsync(default, default, default!).ReturnsForAnyArgs(_ =>
            ++calls <= clashes ? Task.FromException(new VerificationChecklistConflictException()) : Task.CompletedTask);

        await Run(worker);

        Assert.Equal(tries, calls);
    }

    [Fact]
    public async Task Worker_SwallowsAnAiThatFails_AndAppliesNothing()
    {
        var (worker, service) = Worker();
        service.ProposeAsync(default, default, default).ThrowsAsyncForAnyArgs(new AiRateLimitedException());

        await Run(worker);

        await service.DidNotReceiveWithAnyArgs().ApplyAsync(default, default, default!);
    }
}
