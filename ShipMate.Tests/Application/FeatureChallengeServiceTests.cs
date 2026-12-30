using System.Text.Json;
using AutoMapper;
using NSubstitute;
using ShipMate.Application.DTOs.Ai;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Exceptions;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Application.Services;
using ShipMate.Domain.Common;
using ShipMate.Domain.Constants;
using ShipMate.Domain.ValueObjects;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// The AI gateway is faked: it answers with a fixed score for whatever feature it is asked about.
public class FeatureChallengeServiceTests
{
    private readonly IFeatureChallengeRepository _challenges = Substitute.For<IFeatureChallengeRepository>();
    private readonly IProductDefinitionRepository _definitions = Substitute.For<IProductDefinitionRepository>();
    private readonly IWorkspaceMemberRepository _members = Substitute.For<IWorkspaceMemberRepository>();
    private readonly IFeatureAssignmentRepository _assignments = Substitute.For<IFeatureAssignmentRepository>();
    private readonly IWorkspaceAccessGuard _guard = TestGuard.Create();
    private readonly IAiGateway _ai = Substitute.For<IAiGateway>();
    private readonly IWorkspaceNotifier _notifier = Substitute.For<IWorkspaceNotifier>();
    private readonly IGitHubAppService _gitHub = Substitute.For<IGitHubAppService>();
    private readonly IVerificationChecklistRepository _checklists = Substitute.For<IVerificationChecklistRepository>();
    private readonly IVerificationCategorizationQueue _categorization = Substitute.For<IVerificationCategorizationQueue>();
    private readonly InMemoryAuditTrailRepository _auditEntries = new();
    private readonly IShipCardRepository _cards = Substitute.For<IShipCardRepository>();
    private readonly AuditTrail _audit;
    private readonly FeatureChallengeService _service;
    private readonly Guid _manager = Guid.NewGuid();
    private readonly Guid _developer = Guid.NewGuid();
    private readonly Guid _workspaceId = Guid.NewGuid();
    private readonly SnapshotFeature _a = F("a", 2);
    private readonly SnapshotFeature _b = F("b", 3);
    private readonly SnapshotFeature _committed = F("committed", 1, FeatureOrigin.FromCommittedList);
    private readonly MvpSnapshot _snapshot;
    private int _aiScore = 3;

    public FeatureChallengeServiceTests()
    {
        var mapper = Substitute.For<IMapper>();
        mapper.Map<FeatureChallengeDto>(Arg.Any<object>()).Returns(call =>
        {
            var c = (FeatureChallenge)call.Args()[0];
            return new FeatureChallengeDto
            {
                Id = c.Id,
                Status = c.Status,
                ProposedComplexity = c.ProposedComplexity,
                Complexity = c.Complexity,
                Action = c.Action,
                ResultingSnapshotVersion = c.ResultingSnapshotVersion,
                RejectionReason = c.RejectionReason
            };
        });

        _cards.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<ShipCard>());
        _audit = new AuditTrail(_auditEntries);
        _service = new FeatureChallengeService(_challenges, _definitions, _assignments, _members, _guard, _ai, _audit, _notifier, _gitHub, _checklists, _categorization, _cards, mapper);

        _snapshot = new MvpSnapshot { WorkspaceId = _workspaceId, Version = 1, DevCountAtLock = 1 };
        _snapshot.Features.Add(_a);
        _snapshot.Features.Add(_b);
        _snapshot.Features.Add(_committed);
        _definitions.GetLatestSnapshotAsync(_workspaceId).Returns(_snapshot);
        _assignments.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<FeatureAssignment>());
        _definitions.GetByWorkspaceIdAsync(_workspaceId).Returns(new ProductDefinition { Problem = "p", Solution = "s" });

        GivenMembers(Member(_manager, WorkspaceMemberRole.Manager, skill: 5));

        _guard.GetWorkspaceAsManagerAsync(_manager, _workspaceId).Returns(new Workspace());
        _guard.GetWorkspaceAsManagerAsync(_developer, _workspaceId)
            .Returns<Workspace>(_ => throw new WorkspacePermissionDeniedException());
        _guard.GetWorkspaceAsMemberAsync(Arg.Any<Guid>(), _workspaceId).Returns(new Workspace());

        _ai.GenerateJsonAsync(Arg.Any<AiJsonRequest>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var prompt = JsonDocument.Parse(call.Arg<AiJsonRequest>().UserPrompt);
            var id = prompt.RootElement.GetProperty("features")[0].GetProperty("id").GetString();
            return new AiJsonResponse
            {
                Model = "fake",
                Json = $"{{\"scores\":[{{\"feature_id\":\"{id}\",\"complexity\":{_aiScore},\"reason\":\"r\"}}]}}"
            };
        });
    }

    // Version 1 went out with these features.
    private void GivenShipped(params SnapshotFeature[] features)
    {
        _cards.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<ShipCard> { new() { SnapshotVersion = 1 } });
        _checklists.GetCurrentByVersionAsync(_workspaceId, 1).Returns(new VerificationChecklist
        {
            Assignments = features.Select(f => new VerificationFeatureAssignment { FeatureId = f.FeatureId }).ToList()
        });
    }

    [Fact]
    public async Task Approve_AfterShipping_ShippedFeaturesTakeNothingFromTheBudget()
    {
        _a.Complexity = 5;
        _b.Complexity = 5;
        GivenShipped(_a, _b, _committed);

        var next = await Approve(OpenChallenge(complexity: 5), new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        Assert.Equal(4, next.Features.Count);
    }

    // A backup claimed after shipping is Locked in the shipped version, yet was never on its list.
    [Fact]
    public async Task Approve_AfterShipping_AFeatureTheCardDidNotCoverStillCounts()
    {
        _a.Complexity = 5;
        _b.Complexity = 4;
        GivenShipped(_committed);

        await Assert.ThrowsAsync<LockGateFailedException>(() =>
            Approve(OpenChallenge(complexity: 2), new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));
    }

    [Fact]
    public async Task Approve_CarriesTheScopeAndCriteriaOfTheChallenge()
    {
        var challenge = OpenChallenge();
        challenge.Scope = "phạm vi";
        challenge.AcceptanceCriteria = "- Khi tôi trả tiền, tôi thấy biên lai.";

        var next = await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        var added = next.Features.Single(f => f.FeatureId == challenge.FeatureId);
        Assert.Equal(("phạm vi", "- Khi tôi trả tiền, tôi thấy biên lai."), (added.Scope, added.AcceptanceCriteria));
    }

    private void AiDrafts(string json) =>
        _ai.GenerateJsonAsync(Arg.Any<AiJsonRequest>(), Arg.Any<CancellationToken>())
            .Returns(new AiJsonResponse { Model = "fake", Json = json });

    private const string DraftJson = """
        { "clarifying_questions": [
            { "id": "q1", "question": "Trả toàn bộ hay đặt cọc?", "feature_name": "", "suggested_answers": ["Toàn bộ", "Đặt cọc"] },
            { "id": "q2", "question": "Hủy thì có hoàn tiền không?", "feature_name": "", "suggested_answers": ["Có", "Không"] },
            { "id": "q3", "question": "Dùng database nào?", "feature_name": "", "suggested_answers": ["A", "B"] },
            { "id": "q4", "question": "Ai xem được biên lai?", "feature_name": "", "suggested_answers": ["Khách", "Chủ sân"] },
            { "id": "q5", "question": "Trả lỗi thì sao?", "feature_name": "", "suggested_answers": ["Thử lại", "Hủy"] } ],
          "description": " Khách trả tiền sân. ", "scope": "Trả tiền một lần.", "acceptance_criteria": "When tôi trả tiền, tôi thấy biên lai." }
        """;

    [Fact]
    public async Task Draft_AsksAtMostThreePlainQuestions_AndSavesNothing()
    {
        AiDrafts(DraftJson);
        _guard.GetWorkspaceAsMemberAsync(_developer, _workspaceId).Returns(new Workspace());

        var draft = await _service.DraftAsync(_developer, _workspaceId,
            new DraftChallengeRequest { Name = "Thanh toán online", Description = "thanh toán online" });

        Assert.Equal(["q1", "q2", "q4"], draft.ClarifyingQuestions.Select(q => q.Id));
        Assert.Equal("Khách trả tiền sân.", draft.Description);
        Assert.Equal("- Khi tôi trả tiền, tôi thấy biên lai.", draft.AcceptanceCriteria);
        await _challenges.DidNotReceiveWithAnyArgs().AddAsync(default!);
    }

    [Fact]
    public async Task Draft_AfterAnswers_AsksNothingMore()
    {
        AiDrafts(DraftJson);

        var draft = await _service.DraftAsync(_manager, _workspaceId, new DraftChallengeRequest
        {
            Name = "Thanh toán online", Description = "thanh toán online",
            AnsweredQuestions = [new AnsweredQuestionDto { Question = "Trả toàn bộ hay đặt cọc?", Answer = "Toàn bộ" }]
        });

        Assert.Empty(draft.ClarifyingQuestions);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "clarifying_questions": [], "description": "d", "scope": " " }""")]
    public async Task Draft_UnreadableAnswer_IsAnError(string json)
    {
        AiDrafts(json);

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => _service.DraftAsync(
            _manager, _workspaceId, new DraftChallengeRequest { Name = "x", Description = "y" }));
    }

    [Fact]
    public async Task Draft_WithoutCriteria_LeavesThemEmpty()
    {
        AiDrafts("""{ "clarifying_questions": [], "description": "d", "scope": "s" }""");

        var draft = await _service.DraftAsync(_manager, _workspaceId, new DraftChallengeRequest { Name = "x", Description = "y" });

        Assert.Null(draft.AcceptanceCriteria);
    }

    private static SnapshotFeature F(string name, int complexity, FeatureOrigin origin = FeatureOrigin.FromAi) => new()
    {
        FeatureId = Guid.NewGuid(),
        Name = name,
        Complexity = complexity,
        Origin = origin,
        Status = SnapshotFeatureStatus.Locked
    };

    private static WorkspaceMember Member(Guid userId, WorkspaceMemberRole role, int? skill) => new()
    {
        UserId = userId,
        Role = role,
        Status = WorkspaceMemberStatus.Active,
        SkillLevel = skill
    };

    private void GivenMembers(params WorkspaceMember[] members)
    {
        _members.GetByWorkspaceIdAsync(_workspaceId).Returns(members.ToList());
        foreach (var member in members)
        {
            _members.GetByWorkspaceAndUserIdAsync(_workspaceId, member.UserId).Returns(member);
        }
    }

    private FeatureChallenge OpenChallenge(int? complexity = 2)
    {
        var challenge = new FeatureChallenge
        {
            WorkspaceId = _workspaceId,
            RequestedByUserId = _developer,
            Name = "new feature",
            Description = "d",
            Reason = "r",
            ProposedComplexity = 2,
            Complexity = complexity
        };
        _challenges.GetByIdAsync(_workspaceId, challenge.Id).Returns(challenge);
        return challenge;
    }

    private async Task<MvpSnapshot> Approve(FeatureChallenge challenge, ApproveChallengeRequest request)
    {
        MvpSnapshot? saved = null;
        await _definitions.AddSnapshotAsync(Arg.Do<MvpSnapshot>(s => saved = s));

        await _service.ApproveAsync(_manager, _workspaceId, challenge.Id, request);

        return saved!;
    }

    // ---- submit ----

    [Fact]
    public async Task Submit_RecordsTheRequestWithTheAiProposalAndNoConfirmedComplexity()
    {
        _aiScore = 4;

        await _service.SubmitAsync(_developer, _workspaceId,
            new SubmitChallengeRequest { Name = " Export ", Description = "d", Reason = "customer asked" });

        await _challenges.Received(1).AddAsync(Arg.Is<FeatureChallenge>(c =>
            c.Name == "Export"
            && c.RequestedByUserId == _developer
            && c.ProposedComplexity == 4
            && c.Complexity == null
            && c.Status == ChallengeStatus.Open));
        await _challenges.Received(1).SaveChangesAsync();
        // The status goes out as its name, not as a number.
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.FeatureChallengeChanged,
            Arg.Is<object>(p => p.ToString()!.Contains("status = Open")));
    }

    [Fact]
    public async Task Submit_AiScoreOutOfRange_IsRejectedAndNothingStored()
    {
        _aiScore = 9;

        await Assert.ThrowsAsync<AiOutputInvalidException>(() => _service.SubmitAsync(_developer, _workspaceId,
            new SubmitChallengeRequest { Name = "n", Description = "d", Reason = "r" }));

        await _challenges.DidNotReceive().AddAsync(Arg.Any<FeatureChallenge>());
    }

    [Fact]
    public async Task Submit_BeforeTheFirstLock_IsNotFound()
    {
        _definitions.GetLatestSnapshotAsync(_workspaceId).Returns((MvpSnapshot?)null);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.SubmitAsync(_developer, _workspaceId,
            new SubmitChallengeRequest { Name = "n", Description = "d", Reason = "r" }));
    }

    [Fact]
    public async Task Submit_StoresScopeAndCriteria_AndScoresWithTheScope()
    {
        await _service.SubmitAsync(_developer, _workspaceId, new SubmitChallengeRequest
        {
            Name = "n", Description = "d", Reason = "r", Scope = " card payments only ", AcceptanceCriteria = "  "
        });

        await _challenges.Received(1).AddAsync(Arg.Is<FeatureChallenge>(c => c.Scope == "card payments only" && c.AcceptanceCriteria == null));
        await _ai.Received(1).GenerateJsonAsync(
            Arg.Is<AiJsonRequest>(r => r.UserPrompt.Contains("card payments only")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Draft_SendsNoReplacedFeature_AndNeedsAFirstLock()
    {
        _b.Status = SnapshotFeatureStatus.Replaced;
        _b.Name = "gone";
        AiDrafts(DraftJson);
        var request = new DraftChallengeRequest { Name = "x", Description = "y" };

        await _service.DraftAsync(_manager, _workspaceId, request);

        await _ai.Received(1).GenerateJsonAsync(
            Arg.Is<AiJsonRequest>(r => r.UserPrompt.Contains("committed") && !r.UserPrompt.Contains("gone")),
            Arg.Any<CancellationToken>());
        _definitions.GetLatestSnapshotAsync(_workspaceId).Returns((MvpSnapshot?)null);
        await Assert.ThrowsAsync<NotFoundException>(() => _service.DraftAsync(_manager, _workspaceId, request));
    }

    [Fact]
    public async Task Get_AfterShipping_RecommendsAddingBecauseShippedWorkTakesNoBudget()
    {
        _b.Complexity = 7;
        GivenShipped(_a, _b, _committed);
        var challenge = OpenChallenge(complexity: 4);

        var dto = await _service.GetAsync(_manager, _workspaceId, challenge.Id);

        Assert.Equal(ChallengeAction.AddDirectly, dto.Recommendation!.Action);
    }

    // ---- audit trail ----

    [Fact]
    public async Task Approve_WritesAScopeChangeRecordWithTheVersionsAndTheNewHash()
    {
        var challenge = OpenChallenge();

        var next = await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        var record = Assert.Single(_auditEntries.Entries);
        Assert.Equal(AuditTypes.ScopeChange, record.AuditType);
        Assert.Equal(_workspaceId, record.WorkspaceId);
        Assert.Equal(_manager, record.ActorUserId);
        Assert.Contains(challenge.Id.ToString(), record.Payload);
        Assert.Contains("\"action\":\"AddDirectly\"", record.Payload);
        Assert.Contains("\"fromVersion\":1", record.Payload);
        Assert.Contains($"\"toVersion\":{next.Version}", record.Payload);
        Assert.Contains(next.Hash, record.Payload);
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.FeatureChallengeChanged,
            Arg.Is<object>(p => p.ToString()!.Contains("status = Approved")));
    }

    [Fact]
    public async Task Reject_ChangesNoScopeAndWritesNoRecord()
    {
        var challenge = OpenChallenge();

        await _service.RejectAsync(_manager, _workspaceId, challenge.Id, new RejectChallengeRequest());

        Assert.Empty(_auditEntries.Entries);
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.FeatureChallengeChanged,
            Arg.Is<object>(p => p.ToString()!.Contains("status = Rejected")));
    }

    // ---- real-time messages ----

    private static FeatureAssignment HeldBy(SnapshotFeature feature, Guid user) => new()
    {
        FeatureId = feature.FeatureId,
        AssignedUserId = user,
        AssignedUser = new User { DisplayName = "dev" }
    };

    [Fact]
    public async Task Approve_RemoveAndReplace_TellsTheHoldersOfTheRemovedAndTheDependentFeatures()
    {
        var holderOfRemoved = Guid.NewGuid();
        var holderOfDependent = Guid.NewGuid();
        var unrelated = Guid.NewGuid();
        _snapshot.Dependencies.Add(new SnapshotDependency { FeatureId = _b.FeatureId, DependsOnFeatureId = _a.FeatureId });
        _assignments.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<FeatureAssignment>
        {
            HeldBy(_a, holderOfRemoved), HeldBy(_b, holderOfDependent), HeldBy(_committed, unrelated)
        });
        var challenge = OpenChallenge(complexity: 4);

        await Approve(challenge, new ApproveChallengeRequest
        {
            Action = ChallengeAction.RemoveAndReplace,
            RemoveFeatureId = _a.FeatureId,
            DependentsResolution = RemovalDependentsResolution.RemoveDependents
        });

        await _notifier.Received(1).PublishToUsersAsync(
            Arg.Is<IEnumerable<Guid>>(users => users.Order().SequenceEqual(new[] { holderOfRemoved, holderOfDependent }.Order())),
            WorkspaceEvents.FeatureRemoved, Arg.Any<object>());
    }

    // ---- the branch of a replaced feature ----

    private void GivenARepoAndAHeldBranch(out FeatureAssignment held)
    {
        _guard.GetWorkspaceAsManagerAsync(_manager, _workspaceId).Returns(new Workspace
        {
            GitHubRepoOwner = "clinic", GitHubRepoName = "booking", GitHubInstallationId = 42
        });
        held = HeldBy(_a, Guid.NewGuid());
        held.BranchName = "feature/a-dev";
        held.BranchCreatedAt = DateTime.UtcNow;
        _assignments.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<FeatureAssignment> { held });
    }

    private Task<MvpSnapshot> ReplaceA() => Approve(OpenChallenge(complexity: 4), new ApproveChallengeRequest
    {
        Action = ChallengeAction.RemoveAndReplace,
        RemoveFeatureId = _a.FeatureId
    });

    [Fact]
    public async Task Approve_RemoveAndReplace_DeletesTheBranchOfTheFeatureThatWasReplaced()
    {
        GivenARepoAndAHeldBranch(out var held);

        await ReplaceA();

        Assert.NotNull(held.ReleasedAt);
        await _gitHub.Received(1).DeleteBranchAsync(42, "clinic", "booking", "feature/a-dev");
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_WhenTheBranchWasNeverCreated_DeletesNothing()
    {
        GivenARepoAndAHeldBranch(out var held);
        held.BranchCreatedAt = null;

        await ReplaceA();

        await _gitHub.DidNotReceiveWithAnyArgs().DeleteBranchAsync(default, default!, default!, default!);
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_WhenGitHubFails_StillApprovesAndLeavesARecord()
    {
        GivenARepoAndAHeldBranch(out var held);
        _gitHub.DeleteBranchAsync(42, "clinic", "booking", "feature/a-dev")
            .Returns(Task.FromException(new GitHubRequestFailedException()));

        var next = await ReplaceA();

        Assert.Equal(SnapshotFeatureStatus.Replaced, next.Features.Single(f => f.FeatureId == _a.FeatureId).Status);
        Assert.Contains(_auditEntries.Entries, e => e.AuditType == AuditTypes.RepoBranchCleanupFailed);
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_WithoutALinkedRepo_NeverCallsGitHub()
    {
        _assignments.GetByWorkspaceIdAsync(_workspaceId).Returns(new List<FeatureAssignment> { HeldBy(_a, Guid.NewGuid()) });

        await ReplaceA();

        await _gitHub.DidNotReceiveWithAnyArgs().DeleteBranchAsync(default, default!, default!, default!);
    }

    [Fact]
    public async Task Approve_AddDirectly_SendsNoRemovalMessage()
    {
        var challenge = OpenChallenge();

        await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        await _notifier.DidNotReceiveWithAnyArgs().PublishToUsersAsync(default!, default!, default!);
    }

    // ---- confirm complexity ----

    [Fact]
    public async Task ConfirmComplexity_RequesterSetsIt()
    {
        var challenge = OpenChallenge(complexity: null);

        await _service.ConfirmComplexityAsync(_developer, _workspaceId, challenge.Id,
            new ConfirmChallengeComplexityRequest { Complexity = 4 });

        Assert.Equal(4, challenge.Complexity);
        Assert.Equal(2, challenge.ProposedComplexity);
        await _notifier.Received(1).PublishAsync(_workspaceId, WorkspaceEvents.FeatureChallengeChanged, Arg.Any<object>());
    }

    [Fact]
    public async Task ConfirmComplexity_ManagerMayAdjustSomeoneElsesRequest()
    {
        var challenge = OpenChallenge(complexity: null);

        await _service.ConfirmComplexityAsync(_manager, _workspaceId, challenge.Id,
            new ConfirmChallengeComplexityRequest { Complexity = 1 });

        Assert.Equal(1, challenge.Complexity);
    }

    [Fact]
    public async Task ConfirmComplexity_AnotherDeveloper_IsRejected()
    {
        var challenge = OpenChallenge(complexity: null);
        var stranger = Guid.NewGuid();
        GivenMembers(Member(_manager, WorkspaceMemberRole.Manager, 5), Member(stranger, WorkspaceMemberRole.Developer, 3));

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() => _service.ConfirmComplexityAsync(
            stranger, _workspaceId, challenge.Id, new ConfirmChallengeComplexityRequest { Complexity = 4 }));
    }

    [Fact]
    public async Task ConfirmComplexity_AfterTheDecision_IsRejected()
    {
        var challenge = OpenChallenge();
        challenge.Status = ChallengeStatus.Rejected;

        await Assert.ThrowsAsync<ChallengeAlreadyDecidedException>(() => _service.ConfirmComplexityAsync(
            _manager, _workspaceId, challenge.Id, new ConfirmChallengeComplexityRequest { Complexity = 4 }));
    }

    // ---- approve: preconditions ----

    [Fact]
    public async Task Approve_NonManager_IsRejected()
    {
        var challenge = OpenChallenge();

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() => _service.ApproveAsync(
            _developer, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));
    }

    [Fact]
    public async Task Approve_ComplexityNotConfirmed_IsRejected()
    {
        var challenge = OpenChallenge(complexity: null);

        await Assert.ThrowsAsync<ChallengeComplexityNotConfirmedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));
    }

    [Fact]
    public async Task Approve_AlreadyDecided_IsRejected()
    {
        var challenge = OpenChallenge();
        challenge.Status = ChallengeStatus.Approved;

        await Assert.ThrowsAsync<ChallengeAlreadyDecidedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));
    }

    // ---- approve: add directly ----

    [Fact]
    public async Task Approve_AddDirectly_CreatesTheNextVersionAndRecordsTheDecision()
    {
        var challenge = OpenChallenge(complexity: 3);

        var next = await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        Assert.Equal(2, next.Version);
        Assert.Equal(4, next.Features.Count);
        var added = next.Features.Single(f => f.FeatureId == challenge.FeatureId);
        Assert.Equal(SnapshotFeatureStatus.Locked, added.Status);
        Assert.Equal(FeatureOrigin.FromAi, added.Origin);
        Assert.Equal(64, next.Hash.Length);

        Assert.Equal(ChallengeStatus.Approved, challenge.Status);
        Assert.Equal(_manager, challenge.DecidedByUserId);
        Assert.Equal(ChallengeAction.AddDirectly, challenge.Action);
        Assert.Equal(2, challenge.ResultingSnapshotVersion);
        await _challenges.Received().SaveChangesAsync();
    }

    [Fact]
    public async Task Approve_AddDirectly_LeavesThePreviousVersionUntouched()
    {
        var challenge = OpenChallenge(complexity: 3);

        await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        Assert.Equal(3, _snapshot.Features.Count);
        Assert.Equal(1, _snapshot.Version);
    }

    [Fact]
    public async Task Approve_AddDirectly_OverTheBudget_IsBlockedByTheGate()
    {
        var challenge = OpenChallenge(complexity: 5);

        var ex = await Assert.ThrowsAsync<LockGateFailedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));

        Assert.True(ex.Gate.BudgetExceeded);
        await _definitions.DidNotReceive().AddSnapshotAsync(Arg.Any<MvpSnapshot>());
        Assert.Equal(ChallengeStatus.Open, challenge.Status);
    }

    [Fact]
    public async Task Approve_AddDirectly_HarderThanTheBestDeveloper_IsBlockedByTheGate()
    {
        _b.Complexity = 2;
        GivenMembers(Member(_manager, WorkspaceMemberRole.Manager, skill: 2));
        var challenge = OpenChallenge(complexity: 3);

        var ex = await Assert.ThrowsAsync<LockGateFailedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));

        Assert.Single(ex.Gate.SkillCeilingViolations);
    }

    // ---- approve: backup ----

    [Fact]
    public async Task Approve_Backup_AddsTheFeatureAsBackupWhenNobodyCanTakeIt()
    {
        GivenMembers(Member(_manager, WorkspaceMemberRole.Manager, skill: 3), Member(_developer, WorkspaceMemberRole.Developer, 2));
        var challenge = OpenChallenge(complexity: 5);

        var next = await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.Backup });

        Assert.Equal(SnapshotFeatureStatus.Backup, next.Features.Single(f => f.FeatureId == challenge.FeatureId).Status);
    }

    [Fact]
    public async Task Approve_Backup_ForAFeatureSomeoneCanTake_IsRejected()
    {
        var challenge = OpenChallenge(complexity: 3);

        await Assert.ThrowsAsync<BackupNotApplicableException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.Backup }));
    }

    // ---- approve: remove and replace ----

    [Fact]
    public async Task Approve_RemoveAndReplace_SwapsTheFeatureAndRecordsWhatWasRemoved()
    {
        var challenge = OpenChallenge(complexity: 4);

        var next = await Approve(challenge, new ApproveChallengeRequest
        {
            Action = ChallengeAction.RemoveAndReplace,
            RemoveFeatureId = _a.FeatureId
        });

        Assert.Equal(SnapshotFeatureStatus.Replaced, next.Features.Single(f => f.FeatureId == _a.FeatureId).Status);
        Assert.Equal(SnapshotFeatureStatus.Locked, next.Features.Single(f => f.FeatureId == challenge.FeatureId).Status);
        Assert.Equal(_a.FeatureId, challenge.RemovedFeatureId);
        Assert.Equal(SnapshotFeatureStatus.Locked, _a.Status);
    }

    // ---- approve: the Verification Checklist of the new version ----

    private async Task<(MvpSnapshot Next, VerificationChecklist Added)> ApproveCapturingTheChecklist(
        FeatureChallenge challenge, ApproveChallengeRequest request)
    {
        VerificationChecklist? added = null;
        await _checklists.AddAsync(Arg.Do<VerificationChecklist>(c => added = c));

        var next = await Approve(challenge, request);

        return (next, added!);
    }

    [Theory]
    [InlineData(ChallengeAction.AddDirectly, 2)]
    [InlineData(ChallengeAction.RemoveAndReplace, 4)]
    public async Task Approve_AddsAFreshChecklistForTheNewVersion(ChallengeAction action, int complexity)
    {
        var challenge = OpenChallenge(complexity);

        var (next, added) = await ApproveCapturingTheChecklist(challenge, new ApproveChallengeRequest
        {
            Action = action,
            RemoveFeatureId = action == ChallengeAction.RemoveAndReplace ? _a.FeatureId : null
        });

        Assert.NotNull(added);
        Assert.Equal(next.Id, added.MvpSnapshotId);
        Assert.Equal(2, added.SnapshotVersion);
        Assert.Equal(_workspaceId, added.WorkspaceId);
        Assert.Equal(5, added.Items.Count);
        Assert.All(added.Items, i => Assert.False(i.Checked));
        _categorization.Received(1).Enqueue(_workspaceId, 2);
    }

    [Fact]
    public async Task Approve_KeepsWhereTheManagerAndTheAiListedFeatures_AndLeavesOnlyTheNewOneToBeSorted()
    {
        var previous = VerificationChecklist.CreateFor(_snapshot);
        previous.MoveFeature(_a.FeatureId, VerificationItemKeys.BasicCrud, DateTime.UtcNow,
            new VerificationContext(new HashSet<Guid>(), new HashSet<Guid>(), new Dictionary<Guid, FeatureBuildFact>()));
        previous.PlaceByAi([new AiPlacement(_b.FeatureId, VerificationItemKeys.ErrorHandling, "It shows the errors")], DateTime.UtcNow);
        _checklists.GetCurrentByVersionAsync(_workspaceId, _snapshot.Version).Returns(previous);
        var challenge = OpenChallenge(complexity: 2);

        var (_, added) = await ApproveCapturingTheChecklist(challenge,
            new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        var byManager = added.Assignments.Single(a => a.FeatureId == _a.FeatureId);
        Assert.Equal((VerificationItemKeys.BasicCrud, VerificationAssignedBy.Manager), (byManager.ItemKey, byManager.AssignedBy));
        var byAi = added.Assignments.Single(a => a.FeatureId == _b.FeatureId);
        Assert.Equal((VerificationItemKeys.ErrorHandling, VerificationAssignedBy.Ai, "It shows the errors"),
            (byAi.ItemKey, byAi.AssignedBy, byAi.AiReason));
        var unsorted = added.Assignments.Single(a => a.FeatureId == challenge.FeatureId);
        Assert.Equal((VerificationItemKeys.MainUserJourney, VerificationAssignedBy.Default), (unsorted.ItemKey, unsorted.AssignedBy));
    }

    [Fact]
    public async Task Approve_Backup_AlsoAddsAFreshChecklist()
    {
        GivenMembers(Member(_manager, WorkspaceMemberRole.Manager, skill: 3), Member(_developer, WorkspaceMemberRole.Developer, 2));
        var challenge = OpenChallenge(complexity: 5);

        var (next, added) = await ApproveCapturingTheChecklist(challenge, new ApproveChallengeRequest { Action = ChallengeAction.Backup });

        Assert.Equal(next.Id, added.MvpSnapshotId);
        Assert.All(added.Items, i => Assert.False(i.Checked));
    }

    [Fact]
    public async Task Approve_WhenTheGateFails_AddsNoChecklist()
    {
        var challenge = OpenChallenge(complexity: 5);

        await Assert.ThrowsAsync<LockGateFailedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));

        await _checklists.DidNotReceiveWithAnyArgs().AddAsync(default!);
        _categorization.DidNotReceiveWithAnyArgs().Enqueue(default, default);
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_CommittedFeatureNeedsExplicitConfirmation()
    {
        var challenge = OpenChallenge(complexity: 2);
        var request = new ApproveChallengeRequest { Action = ChallengeAction.RemoveAndReplace, RemoveFeatureId = _committed.FeatureId };

        await Assert.ThrowsAsync<CommittedRemovalNotConfirmedException>(() =>
            _service.ApproveAsync(_manager, _workspaceId, challenge.Id, request));

        request.ConfirmCommittedRemoval = true;
        await _service.ApproveAsync(_manager, _workspaceId, challenge.Id, request);

        Assert.True(challenge.CommittedRemovalConfirmed);
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_WithDependents_ListsThemUntilTheManagerChooses()
    {
        _snapshot.Dependencies.Add(new SnapshotDependency { FeatureId = _b.FeatureId, DependsOnFeatureId = _a.FeatureId });
        var challenge = OpenChallenge(complexity: 4);
        var request = new ApproveChallengeRequest { Action = ChallengeAction.RemoveAndReplace, RemoveFeatureId = _a.FeatureId };

        var ex = await Assert.ThrowsAsync<DependentsResolutionRequiredException>(() =>
            _service.ApproveAsync(_manager, _workspaceId, challenge.Id, request));
        Assert.Equal(_b.FeatureId, Assert.Single(ex.AffectedDependents).Id);

        request.DependentsResolution = RemovalDependentsResolution.RemoveDependents;
        var next = await Approve(challenge, request);

        Assert.Equal(SnapshotFeatureStatus.Replaced, next.Features.Single(f => f.FeatureId == _b.FeatureId).Status);
        Assert.Equal(RemovalDependentsResolution.RemoveDependents, challenge.DependentsResolution);
    }

    [Fact]
    public async Task Approve_RemoveAndReplace_UnknownFeature_IsNotFound()
    {
        var challenge = OpenChallenge(complexity: 2);

        await Assert.ThrowsAsync<NotFoundException>(() => _service.ApproveAsync(_manager, _workspaceId, challenge.Id,
            new ApproveChallengeRequest { Action = ChallengeAction.RemoveAndReplace, RemoveFeatureId = Guid.NewGuid() }));
    }

    // ---- reject ----

    [Fact]
    public async Task Reject_EndsTheChallengeAndChangesNothingInTheSnapshot()
    {
        var challenge = OpenChallenge();

        await _service.RejectAsync(_manager, _workspaceId, challenge.Id, new RejectChallengeRequest { Reason = "  out of scope " });

        Assert.Equal(ChallengeStatus.Rejected, challenge.Status);
        Assert.Equal("out of scope", challenge.RejectionReason);
        Assert.Equal(_manager, challenge.DecidedByUserId);
        await _definitions.DidNotReceive().AddSnapshotAsync(Arg.Any<MvpSnapshot>());
    }

    [Fact]
    public async Task Reject_AlreadyDecided_IsRejected()
    {
        var challenge = OpenChallenge();
        challenge.Status = ChallengeStatus.Approved;

        await Assert.ThrowsAsync<ChallengeAlreadyDecidedException>(() =>
            _service.RejectAsync(_manager, _workspaceId, challenge.Id, new RejectChallengeRequest()));
    }

    [Fact]
    public async Task Reject_NonManager_IsRejected()
    {
        var challenge = OpenChallenge();

        await Assert.ThrowsAsync<WorkspacePermissionDeniedException>(() =>
            _service.RejectAsync(_developer, _workspaceId, challenge.Id, new RejectChallengeRequest()));
    }

    // ---- read ----

    [Fact]
    public async Task Get_OpenChallengeWithComplexity_ComesWithARecommendation()
    {
        var challenge = OpenChallenge(complexity: 3);

        var dto = await _service.GetAsync(_manager, _workspaceId, challenge.Id);

        Assert.Equal(ChallengeAction.AddDirectly, dto.Recommendation!.Action);
    }

    [Fact]
    public async Task Get_ComplexityNotConfirmedYet_HasNoRecommendation()
    {
        var challenge = OpenChallenge(complexity: null);

        var dto = await _service.GetAsync(_manager, _workspaceId, challenge.Id);

        Assert.Null(dto.Recommendation);
    }

    [Fact]
    public async Task Get_WhenTheBudgetIsFull_RecommendsReplacingAndNamesTheCandidateAndWhoDependsOnIt()
    {
        _b.Complexity = 7;
        _snapshot.Dependencies.Add(new SnapshotDependency { FeatureId = _committed.FeatureId, DependsOnFeatureId = _b.FeatureId });
        var challenge = OpenChallenge(complexity: 4);

        var dto = await _service.GetAsync(_manager, _workspaceId, challenge.Id);

        Assert.Equal(ChallengeAction.RemoveAndReplace, dto.Recommendation!.Action);
        Assert.Equal(_b.FeatureId, dto.Recommendation.FeatureToRemove!.Id);
        Assert.Equal(_committed.FeatureId, Assert.Single(dto.Recommendation.AffectedDependents).Id);
    }

    [Fact]
    public async Task Get_UnknownChallenge_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _service.GetAsync(_manager, _workspaceId, Guid.NewGuid()));
    }

    // ---- the budget is the workspace's own ----

    [Fact]
    public async Task Approve_AddDirectly_WhatBlocksAtTenPerDeveloper_PassesInAWorkspaceWithABiggerBudget()
    {
        _guard.GetWorkspaceAsManagerAsync(_manager, _workspaceId).Returns(new Workspace { ComplexityBudgetPerDeveloper = 50 });
        var challenge = OpenChallenge(complexity: 5);

        var next = await Approve(challenge, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly });

        Assert.Equal(2, next.Version);
        Assert.Equal(ChallengeStatus.Approved, challenge.Status);
    }

    [Fact]
    public async Task Approve_AddDirectly_ASmallerWorkspaceBudget_BlocksWhatTenWouldAllow()
    {
        _guard.GetWorkspaceAsManagerAsync(_manager, _workspaceId).Returns(new Workspace { ComplexityBudgetPerDeveloper = 5 });
        var challenge = OpenChallenge(complexity: 1);

        var ex = await Assert.ThrowsAsync<LockGateFailedException>(() => _service.ApproveAsync(
            _manager, _workspaceId, challenge.Id, new ApproveChallengeRequest { Action = ChallengeAction.AddDirectly }));

        Assert.True(ex.Gate.BudgetExceeded);
        Assert.Equal(5, ex.Gate.Budget);
    }

    [Fact]
    public async Task Get_RecommendationUsesTheWorkspaceBudget()
    {
        _b.Complexity = 7;
        var challenge = OpenChallenge(complexity: 4);
        _guard.GetWorkspaceAsMemberAsync(Arg.Any<Guid>(), _workspaceId).Returns(new Workspace { ComplexityBudgetPerDeveloper = 50 });

        var dto = await _service.GetAsync(_manager, _workspaceId, challenge.Id);

        Assert.Equal(ChallengeAction.AddDirectly, dto.Recommendation!.Action);
    }

    [Fact]
    public async Task Submit_KeepsTheLayerOfTheNewFeature()
    {
        await _service.SubmitAsync(_developer, _workspaceId,
            new SubmitChallengeRequest { Name = "n", Description = "d", Reason = "r", Layer = FeatureLayer.Frontend });

        await _challenges.Received(1).AddAsync(Arg.Is<FeatureChallenge>(c => c.Layer == FeatureLayer.Frontend));
    }
}
