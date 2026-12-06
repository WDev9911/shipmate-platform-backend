using ShipMate.Domain.Constants;
using ShipMate.Domain.Entities;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Tests.Domain;

public class VerificationChecklistTests
{
    private static readonly DateTime Now = new(2026, 11, 13, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = Now.AddHours(1);
    private const string Tried = "Tried it on the live site";

    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly SnapshotFeature _feature = Feature("a");

    private static SnapshotFeature Feature(string name, SnapshotFeatureStatus status = SnapshotFeatureStatus.Locked) =>
        new() { FeatureId = Guid.NewGuid(), Name = name, Complexity = 2, Status = status };

    // A version with no locked feature: every check is a direct one.
    private static VerificationChecklist New() =>
        VerificationChecklist.CreateFor(new MvpSnapshot { WorkspaceId = Guid.NewGuid(), Version = 3 });

    private VerificationChecklist WithFeature()
    {
        var snapshot = new MvpSnapshot { WorkspaceId = Guid.NewGuid(), Version = 3 };
        snapshot.Features.Add(_feature);
        return VerificationChecklist.CreateFor(snapshot);
    }

    // A team of two, both counting, unless a test says otherwise.
    private VerificationContext Team(
        string? approvedSha = "sha1", DateTime? approvedAt = null, Guid[]? active = null, Guid[]? counting = null,
        DateTime? shippedAt = null) =>
        new(
            (active ?? [_user, _other]).ToHashSet(),
            (counting ?? active ?? [_user, _other]).ToHashSet(),
            new Dictionary<Guid, FeatureBuildFact>
            {
                [_feature.FeatureId] = new(approvedSha, _user, approvedAt ?? Now.AddHours(-1))
            },
            shippedAt);

    private VerificationChecklist TickedExcept(string leftOut)
    {
        var checklist = New();
        foreach (var key in VerificationItemKeys.All.Where(k => k != leftOut))
        {
            checklist.Check(key, true, null, _user, Now, Team());
        }

        return checklist;
    }

    private static VerificationChecklistItem Item(VerificationChecklist checklist, string key) =>
        checklist.Items.Single(i => i.ItemKey == key);

    private VerificationFeatureState FeatureState(VerificationChecklist checklist, VerificationContext context) =>
        checklist.Evaluate(context).Items.SelectMany(i => i.Features).Single();

    // ---- creating ----

    [Fact]
    public void CreateFor_HasTheFiveItems_AllApplicableAndUnchecked()
    {
        var snapshot = new MvpSnapshot { WorkspaceId = Guid.NewGuid(), Version = 3 };

        var checklist = VerificationChecklist.CreateFor(snapshot);

        Assert.Equal(snapshot.Id, checklist.MvpSnapshotId);
        Assert.Equal(snapshot.WorkspaceId, checklist.WorkspaceId);
        Assert.Equal(3, checklist.SnapshotVersion);
        Assert.Equal(VerificationItemKeys.All, checklist.Items.Select(i => i.ItemKey).ToList());
        Assert.All(checklist.Items, i =>
        {
            Assert.Equal(checklist.Id, i.ChecklistId);
            Assert.True(i.Applicable);
            Assert.False(i.Checked);
        });
        var state = checklist.Evaluate(Team());
        Assert.False(state.Done);
        Assert.Null(state.CompletedAt);
    }

    [Fact]
    public void CreateFor_ListsOnlyLockedFeatures_UnderTheMainJourney()
    {
        var snapshot = new MvpSnapshot { WorkspaceId = Guid.NewGuid(), Version = 1 };
        snapshot.Features.Add(_feature);
        snapshot.Features.Add(Feature("backup", SnapshotFeatureStatus.Backup));
        snapshot.Features.Add(Feature("replaced", SnapshotFeatureStatus.Replaced));

        var checklist = VerificationChecklist.CreateFor(snapshot);

        var assignment = Assert.Single(checklist.Assignments);
        Assert.Equal(_feature.FeatureId, assignment.FeatureId);
        Assert.Equal(VerificationItemKeys.MainUserJourney, assignment.ItemKey);
        Assert.Equal(VerificationAssignedBy.Default, assignment.AssignedBy);
    }

    // ---- direct ticks ----

    [Fact]
    public void Check_TheLastApplicableItem_CompletesTheList_AndSetsCompletedAt()
    {
        var checklist = TickedExcept(VerificationItemKeys.BasicCrud);

        var result = checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Later, Team());

        Assert.Equal(ChecklistTransition.Completed, result.Transition);
        Assert.True(checklist.Evaluate(Team()).Done);
        Assert.Equal(Later, checklist.Evaluate(Team()).CompletedAt);
    }

    [Fact]
    public void Uncheck_AfterCompletion_ReopensIt_AndClearsCompletedAt()
    {
        var checklist = TickedExcept("none");

        var result = checklist.Check(VerificationItemKeys.BasicCrud, false, null, _user, Later, Team());

        Assert.Equal(ChecklistTransition.Reopened, result.Transition);
        Assert.False(checklist.Evaluate(Team()).Done);
        Assert.Null(checklist.Evaluate(Team()).CompletedAt);
    }

    [Fact]
    public void Check_SameValueTwice_ReportsNoTransition()
    {
        var checklist = TickedExcept("none");

        var result = checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Later, Team());

        Assert.Equal(ChecklistTransition.None, result.Transition);
        Assert.Equal(Now, checklist.Evaluate(Team()).CompletedAt);
    }

    [Fact]
    public void Check_RecordsWhoAndWhen_AndTheNote()
    {
        var checklist = New();

        checklist.Check(VerificationItemKeys.MainUserJourney, true, "  Booked, confirmed, viewed  ", _user, Now, Team());

        var item = Item(checklist, VerificationItemKeys.MainUserJourney);
        Assert.True(item.Checked);
        Assert.Equal(_user, item.CheckedByUserId);
        Assert.Equal(Now, item.CheckedAt);
        Assert.Equal("Booked, confirmed, viewed", item.Note);
    }

    [Fact]
    public void Check_WithoutANote_KeepsTheOldOne_AndABlankNoteClearsIt()
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.BasicCrud, true, "first", _user, Now, Team());

        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Later, Team());
        Assert.Equal("first", Item(checklist, VerificationItemKeys.BasicCrud).Note);

        checklist.Check(VerificationItemKeys.BasicCrud, true, "  ", _user, Later, Team());
        Assert.Null(Item(checklist, VerificationItemKeys.BasicCrud).Note);
    }

    [Fact]
    public void Check_AnItemAlreadyTicked_KeepsWhoAndWhen_AndSavesTheNote()
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Now, Team());

        checklist.Check(VerificationItemKeys.BasicCrud, true, "Tried every form", _other, Later, Team());

        var item = Item(checklist, VerificationItemKeys.BasicCrud);
        Assert.True(item.Checked);
        Assert.Equal(_user, item.CheckedByUserId);
        Assert.Equal(Now, item.CheckedAt);
        Assert.Equal("Tried every form", item.Note);
    }

    [Fact]
    public void Uncheck_ClearsWhoAndWhen_ButKeepsTheNote()
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.BasicCrud, true, "worked", _user, Now, Team());

        checklist.Check(VerificationItemKeys.BasicCrud, false, null, _user, Later, Team());

        var item = Item(checklist, VerificationItemKeys.BasicCrud);
        Assert.False(item.Checked);
        Assert.Null(item.CheckedByUserId);
        Assert.Null(item.CheckedAt);
        Assert.Equal("worked", item.Note);
    }

    [Fact]
    public void Check_ANotApplicableItem_IsRejected()
    {
        var checklist = New();
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        var result = checklist.Check(VerificationItemKeys.Authentication, true, null, _user, Later, Team());

        Assert.Equal(ChecklistEditError.ItemNotApplicable, result.Error);
        Assert.False(Item(checklist, VerificationItemKeys.Authentication).Checked);
    }

    [Fact]
    public void Uncheck_ANotApplicableItem_DoesNothing()
    {
        var checklist = New();
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        var result = checklist.Check(VerificationItemKeys.Authentication, false, null, _user, Later, Team());

        Assert.Equal(ChecklistEditError.None, result.Error);
        Assert.Equal(ChecklistTransition.None, result.Transition);
    }

    [Fact]
    public void Check_AnItemWithFeatures_IsRejected()
    {
        var checklist = WithFeature();

        var result = checklist.Check(VerificationItemKeys.MainUserJourney, true, null, _user, Now, Team());

        Assert.Equal(ChecklistEditError.ItemHasFeatures, result.Error);
    }

    [Fact]
    public void Check_BeforeEveryFeatureIsConfirmed_IsRejected()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());

        var result = checklist.Check(VerificationItemKeys.ProductionConfig, true, null, _user, Later, Team());

        Assert.Equal(ChecklistEditError.FeaturesNotVerified, result.Error);

        checklist.Confirm(_feature.FeatureId, _other, Tried, "sha1", Later, Team());
        Assert.Equal(ChecklistEditError.None,
            checklist.Check(VerificationItemKeys.ProductionConfig, true, null, _user, Later, Team()).Error);
    }

    [Fact]
    public void ADirectTick_StopsCounting_OnceAFeatureIsApprovedAfterIt_AndCanBeMadeAgain()
    {
        var solo = Team(counting: [_user], active: [_user]);
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, solo);
        checklist.Check(VerificationItemKeys.ProductionConfig, true, null, _user, Now, solo);

        var approvedAgain = Team("sha2", approvedAt: Later, active: [_user]);
        var item = checklist.Evaluate(approvedAgain).Items.Single(i => i.ItemKey == VerificationItemKeys.ProductionConfig);
        Assert.False(item.Done);
        Assert.Equal(VerificationGap.CodeChanged, item.TickGap);

        var muchLater = Later.AddHours(1);
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha2", muchLater, approvedAgain);
        checklist.Check(VerificationItemKeys.ProductionConfig, true, null, _user, muchLater, approvedAgain);
        Assert.Equal(muchLater, Item(checklist, VerificationItemKeys.ProductionConfig).CheckedAt);
        Assert.True(checklist.Evaluate(approvedAgain).Items.Single(i => i.ItemKey == VerificationItemKeys.ProductionConfig).Done);
    }

    [Theory]
    [InlineData(false, VerificationGap.LeftWorkspace)]
    [InlineData(true, VerificationGap.AccountLocked)]
    public void ADirectTick_OfSomeoneNoLongerCounting_DoesNotCount(bool stillMember, VerificationGap gap)
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Now, Team());

        var context = Team(active: stillMember ? [_user, _other] : [_other], counting: [_other]);

        var item = checklist.Evaluate(context).Items.Single(i => i.ItemKey == VerificationItemKeys.BasicCrud);
        Assert.False(item.Done);
        Assert.Equal(gap, item.TickGap);
    }

    // ---- confirming features ----

    [Fact]
    public void ATeamOfTwo_NeedsTwoDifferentPeople()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());
        checklist.Confirm(_feature.FeatureId, _user, "Tried it once more", "sha1", Later, Team());

        var one = FeatureState(checklist, Team());
        Assert.Equal(2, checklist.Evaluate(Team()).RequiredConfirmations);
        Assert.Single(one.Confirmations);
        Assert.False(one.Done);
        Assert.Equal(Now, checklist.Confirmations.Single().ConfirmedAt);
        Assert.Equal("Tried it once more", checklist.Confirmations.Single().Note);

        checklist.Confirm(_feature.FeatureId, _other, Tried, "sha1", Later, Team());
        Assert.True(FeatureState(checklist, Team()).Done);
    }

    [Fact]
    public void ATeamOfOne_NeedsOnlyItself()
    {
        var solo = Team(active: [_user]);
        var checklist = WithFeature();

        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, solo);

        Assert.Equal(1, checklist.Evaluate(solo).RequiredConfirmations);
        Assert.True(FeatureState(checklist, solo).Done);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("too short")]
    public void Confirm_WithoutSayingWhatWasTried_IsRejected(string? note)
    {
        var checklist = WithFeature();

        var result = checklist.Confirm(_feature.FeatureId, _user, note, "sha1", Now, Team());

        Assert.Equal(ChecklistEditError.NoteRequired, result.Error);
        Assert.Empty(checklist.Confirmations);
    }

    [Fact]
    public void Confirm_AFeatureNotOnTheList_IsRejected()
    {
        var result = WithFeature().Confirm(Guid.NewGuid(), _user, Tried, "sha1", Now, Team());

        Assert.Equal(ChecklistEditError.FeatureUnknown, result.Error);
    }

    [Theory]
    [InlineData("sha2")]
    [InlineData(null)] // the newest submission is not approved
    public void AConfirmation_OfOtherCode_DoesNotCount(string? approvedShaNow)
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());

        var confirmation = Assert.Single(FeatureState(checklist, Team(approvedShaNow)).Confirmations);

        Assert.Equal(VerificationGap.CodeChanged, confirmation.Gap);
    }

    [Fact]
    public void Confirm_NewCode_MovesTheTime()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());

        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha2", Later, Team("sha2"));

        var own = Assert.Single(checklist.Confirmations);
        Assert.Equal("sha2", own.ApprovedSha);
        Assert.Equal(Later, own.ConfirmedAt);
    }

    [Fact]
    public void AMemberWhoLeft_OrIsLocked_NoLongerCounts()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _other, Tried, "sha1", Now, Team());

        Assert.Equal(VerificationGap.LeftWorkspace,
            FeatureState(checklist, Team(active: [_user])).Confirmations.Single().Gap);
        Assert.Equal(VerificationGap.AccountLocked,
            FeatureState(checklist, Team(counting: [_user])).Confirmations.Single().Gap);
        Assert.Equal(1, checklist.Evaluate(Team(counting: [_user])).RequiredConfirmations);
    }

    [Fact]
    public void Withdraw_TakesBackOnlyTheMembersOwn()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());
        checklist.Confirm(_feature.FeatureId, _other, Tried, "sha1", Now, Team());

        checklist.Withdraw(_feature.FeatureId, _user, Later, Team());

        Assert.Equal(_other, Assert.Single(checklist.Confirmations).UserId);
        Assert.Equal(ChecklistEditError.FeatureUnknown, checklist.Withdraw(Guid.NewGuid(), _user, Later, Team()).Error);
    }

    [Fact]
    public void AShippedVersion_StandsAsItWas_WhateverHappensAfter()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team());

        var state = checklist.Evaluate(Team("sha9", active: [], shippedAt: Later));

        Assert.True(state.Done);
        Assert.Empty(state.MissingItems);
        Assert.Equal(Later, state.CompletedAt);
        Assert.All(state.Items, i => Assert.Null(i.TickGap));
        Assert.True(state.Items.SelectMany(i => i.Features).Single().Confirmations.Single().Counted);
    }

    // ---- moving features ----

    [Fact]
    public void MoveFeature_KeepsConfirmations_AndClearsTheDirectTickOfTheTarget()
    {
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, Team(active: [_user]));
        checklist.Check(VerificationItemKeys.BasicCrud, true, "checked before", _user, Now, Team(active: [_user]));

        var result = checklist.MoveFeature(_feature.FeatureId, VerificationItemKeys.BasicCrud, Later, Team(active: [_user]));

        Assert.Equal(ChecklistEditError.None, result.Error);
        var assignment = Assert.Single(checklist.Assignments);
        Assert.Equal(VerificationItemKeys.BasicCrud, assignment.ItemKey);
        Assert.Equal(VerificationAssignedBy.Manager, assignment.AssignedBy);
        Assert.Single(checklist.Confirmations);
        Assert.False(Item(checklist, VerificationItemKeys.BasicCrud).Checked);
        // The main journey is left without features, so it has to be ticked itself.
        Assert.Contains(VerificationItemKeys.MainUserJourney, checklist.Evaluate(Team(active: [_user])).MissingItems);
    }

    [Fact]
    public void MoveFeature_ToANotApplicableItem_IsRejected()
    {
        var checklist = WithFeature();
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        var result = checklist.MoveFeature(_feature.FeatureId, VerificationItemKeys.Authentication, Later, Team());

        Assert.Equal(ChecklistEditError.TargetNotApplicable, result.Error);
        Assert.Equal(VerificationItemKeys.MainUserJourney, checklist.Assignments.Single().ItemKey);
    }

    // ---- sorting by the AI ----

    private AiPlacement Under(string key, string? reason = "It manages data") => new(_feature.FeatureId, key, reason);

    [Fact]
    public void PlaceByAi_ListsAFeatureNobodySorted_WithItsReason()
    {
        var checklist = WithFeature();

        var taken = checklist.PlaceByAi([Under(VerificationItemKeys.BasicCrud, "  It manages data  ")], Later);

        Assert.True(taken);
        var assignment = Assert.Single(checklist.Assignments);
        Assert.Equal(VerificationItemKeys.BasicCrud, assignment.ItemKey);
        Assert.Equal(VerificationAssignedBy.Ai, assignment.AssignedBy);
        Assert.Equal("It manages data", assignment.AiReason);
        Assert.Equal(1, checklist.Revision);
    }

    [Fact]
    public void PlaceByAi_CanSayTheMainJourney_AndCutsALongReason()
    {
        var checklist = WithFeature();

        checklist.PlaceByAi([Under(VerificationItemKeys.MainUserJourney, new string('x', 900))], Later);

        var assignment = checklist.Assignments.Single();
        Assert.Equal(VerificationAssignedBy.Ai, assignment.AssignedBy);
        Assert.Equal(VerificationChecklist.MaximumAiReasonLength, assignment.AiReason!.Length);
    }

    [Fact]
    public void PlaceByAi_LeavesWhatTheManagerPlaced()
    {
        var checklist = WithFeature();
        checklist.MoveFeature(_feature.FeatureId, VerificationItemKeys.ErrorHandling, Now, Team());

        var taken = checklist.PlaceByAi([Under(VerificationItemKeys.BasicCrud)], Later);

        Assert.False(taken);
        Assert.Equal(VerificationItemKeys.ErrorHandling, checklist.Assignments.Single().ItemKey);
        Assert.Equal(1, checklist.Revision);
    }

    [Theory]
    [InlineData(VerificationItemKeys.Authentication)] // marked not applicable below
    [InlineData("deploys_on_friday")]
    public void PlaceByAi_LeavesAFeatureSentToACheckThatDoesNotApplyOrExist(string key)
    {
        var checklist = WithFeature();
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        Assert.False(checklist.PlaceByAi([Under(key), new AiPlacement(Guid.NewGuid(), key, null)], Later));

        Assert.Equal(VerificationAssignedBy.Default, checklist.Assignments.Single().AssignedBy);
    }

    [Fact]
    public void PlaceByAi_ClearsTheDirectTickOfACheckThatGetsItsFirstFeature_AndKeepsConfirmations()
    {
        var solo = Team(active: [_user]);
        var checklist = WithFeature();
        checklist.Confirm(_feature.FeatureId, _user, Tried, "sha1", Now, solo);
        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Now, solo);

        checklist.PlaceByAi([Under(VerificationItemKeys.BasicCrud)], Later);

        Assert.False(Item(checklist, VerificationItemKeys.BasicCrud).Checked);
        Assert.Single(checklist.Confirmations);
    }

    // ---- skipping a check ----

    [Fact]
    public void MarkNotApplicable_AnItemWithFeatures_IsRejected()
    {
        var checklist = WithFeature();
        checklist.MoveFeature(_feature.FeatureId, VerificationItemKeys.BasicCrud, Now, Team());

        var result = checklist.SetApplicability(VerificationItemKeys.BasicCrud, false, "Not for this product", Later, Team());

        Assert.Equal(ChecklistEditError.ItemHasFeatures, result.Error);
        Assert.True(Item(checklist, VerificationItemKeys.BasicCrud).Applicable);
    }

    [Fact]
    public void MarkNotApplicable_TheLastUncheckedItem_CompletesTheList()
    {
        var checklist = TickedExcept(VerificationItemKeys.Authentication);

        var result = checklist.SetApplicability(
            VerificationItemKeys.Authentication, false, "No accounts in this product", Later, Team());

        Assert.Equal(ChecklistTransition.Completed, result.Transition);
        Assert.True(checklist.Evaluate(Team()).Done);
        Assert.Equal("No accounts in this product", Item(checklist, VerificationItemKeys.Authentication).NotApplicableReason);
    }

    [Fact]
    public void MarkNotApplicable_MainUserJourney_IsRejected()
    {
        var checklist = New();

        var result = checklist.SetApplicability(
            VerificationItemKeys.MainUserJourney, false, "Not for this product", Now, Team());

        Assert.Equal(ChecklistEditError.MainJourneyRequired, result.Error);
        Assert.True(Item(checklist, VerificationItemKeys.MainUserJourney).Applicable);
    }

    [Fact]
    public void MarkApplicableAgain_UnchecksIt_AndReopens()
    {
        var checklist = TickedExcept(VerificationItemKeys.Authentication);
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        var result = checklist.SetApplicability(VerificationItemKeys.Authentication, true, null, Later, Team());

        Assert.Equal(ChecklistTransition.Reopened, result.Transition);
        var item = Item(checklist, VerificationItemKeys.Authentication);
        Assert.True(item.Applicable);
        Assert.Null(item.NotApplicableReason);
        Assert.False(item.Checked);
    }

    [Fact]
    public void SayingAgainWhatIsAlreadySo_DoesNotWipeATick()
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Now, Team());

        checklist.SetApplicability(VerificationItemKeys.BasicCrud, true, null, Later, Team());

        Assert.True(Item(checklist, VerificationItemKeys.BasicCrud).Checked);
    }

    [Fact]
    public void MissingItems_SkipsNotApplicable_AndKeepsTheFixedOrder()
    {
        var checklist = New();
        checklist.Check(VerificationItemKeys.MainUserJourney, true, null, _user, Now, Team());
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());

        Assert.Equal(
            [VerificationItemKeys.ProductionConfig, VerificationItemKeys.BasicCrud, VerificationItemKeys.ErrorHandling],
            checklist.Evaluate(Team()).MissingItems);
    }

    [Fact]
    public void EveryEdit_RaisesTheRevision()
    {
        var checklist = New();
        Assert.Equal(0, checklist.Revision);

        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Now, Team());
        checklist.SetApplicability(VerificationItemKeys.Authentication, false, "No accounts in this product", Now, Team());
        checklist.Check(VerificationItemKeys.BasicCrud, true, null, _user, Later, Team());

        Assert.Equal(3, checklist.Revision);
    }
}
