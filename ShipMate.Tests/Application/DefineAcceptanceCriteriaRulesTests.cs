using ShipMate.Application.Ai.Define;
using ShipMate.Domain.Enums;

namespace ShipMate.Tests.Application;

// BE-2b: what the prompt can't make the AI keep to, the backend does before saving the acceptance criteria.
public class DefineAcceptanceCriteriaRulesTests
{
    private const string Vietnamese = "Bệnh nhân xem giờ trống và tự đặt lịch khám online.";
    private const string English = "Patients see free slots and book an appointment online.";

    private static DefineFeatureOutput Feature(
        string criteria, AiVerdict verdict = AiVerdict.Required, string name = "Đặt lịch", params DefineEdgeCaseOutput[] edgeCases) => new()
    {
        Id = "f1",
        Name = name,
        AcceptanceCriteria = criteria,
        EdgeCases = edgeCases.ToList(),
        AiAssessment = new DefineAiAssessmentOutput { Verdict = verdict, Reason = "r" }
    };

    private static DefineEdgeCaseOutput Edge(string text, DefineEdgeCaseKind kind = DefineEdgeCaseKind.Unavailable) =>
        new() { Kind = kind, Text = text };

    private static (DefineFeatureOutput Feature, DefineAcceptanceCriteriaReport Report) Apply(
        DefineFeatureOutput feature, string visionPrompt = Vietnamese, params string[] committedDescriptions)
    {
        var output = new DefineAnalysisOutput { Features = [feature] };
        var report = DefineAcceptanceCriteriaRules.Apply(output, visionPrompt, committedDescriptions);
        return (output.Features.Single(), report);
    }

    // ---- putting the text together ----

    [Fact]
    public void OneLine_IsSavedAsOneBullet()
    {
        var (feature, report) = Apply(Feature("Khi tôi chọn giờ trống, tôi thấy lịch hẹn của mình."));

        Assert.Equal("- Khi tôi chọn giờ trống, tôi thấy lịch hẹn của mình.", feature.AcceptanceCriteria);
        Assert.True(report.IsClean);
    }

    [Fact]
    public void TwoLines_AndTheEdgeCase_AreEachABullet_WithoutTheBulletsTheAiAddedItself()
    {
        var (feature, _) = Apply(Feature(
            "- When tôi chọn ngày, tôi thấy giờ trống.\n\n  -  When tôi đặt giờ, tôi thấy mã lịch hẹn.  ",
            edgeCases: Edge("- When ngày đó không còn giờ trống, tôi thấy thông báo.", DefineEdgeCaseKind.EmptyResult)));

        Assert.Equal(
            "- Khi tôi chọn ngày, tôi thấy giờ trống.\n- Khi tôi đặt giờ, tôi thấy mã lịch hẹn.\n- Khi ngày đó không còn giờ trống, tôi thấy thông báo.",
            feature.AcceptanceCriteria);
        Assert.Equal(DefineEdgeCaseKind.EmptyResult, Assert.Single(feature.EdgeCases).Kind);
    }

    [Fact]
    public void NothingWritten_IsSavedAsNothing()
    {
        var (feature, _) = Apply(Feature("  \n - "));

        Assert.Equal(string.Empty, feature.AcceptanceCriteria);
    }

    // ---- "Khi" or "When" opens every line ----

    [Theory]
    [InlineData("Khi tôi đặt lịch, tôi thấy mã.", "- Khi tôi đặt lịch, tôi thấy mã.")]
    [InlineData("khi tôi đặt lịch, tôi thấy mã.", "- Khi tôi đặt lịch, tôi thấy mã.")]
    [InlineData("when I book, I see the code.", "- When I book, I see the code.")]
    [InlineData("When tôi đặt lịch, tôi thấy mã.", "- Khi tôi đặt lịch, tôi thấy mã.")]
    [InlineData("Khi khách quét mã bàn, trang cho xem menu quán.", "- Khi khách quét mã bàn, trang cho xem menu quán.")]
    [InlineData("When khách quét mã bàn, trang cho xem menu quán.", "- Khi khách quét mã bàn, trang cho xem menu quán.")]
    [InlineData("Khi I book, I see the code.", "- When I book, I see the code.")]
    [InlineData("When I order at the café, I see it.", "- When I order at the café, I see it.")]
    [InlineData("Khiếu nại được ghi lại.", "- Khiếu nại được ghi lại.")]
    public void EveryLine_OpensWithTheWordOfItsLanguage(string written, string saved)
    {
        var (feature, _) = Apply(Feature(written));

        Assert.Equal(saved, feature.AcceptanceCriteria);
    }

    [Fact]
    public void AnOpeningRewritten_IsCounted()
    {
        var (_, report) = Apply(Feature("When tôi đặt lịch, tôi thấy mã.", edgeCases: Edge("When giờ đã có người đặt, tôi thấy báo đã hết chỗ.")));

        Assert.Equal(2, report.OpeningsRewritten);
    }

    // ---- edge cases ----

    [Fact]
    public void OnlyTheFirstEdgeCase_IsKept()
    {
        var (feature, report) = Apply(Feature("When tôi đặt lịch, tôi thấy mã.",
            edgeCases: [Edge("When giờ vừa có người đặt, tôi thấy báo hết chỗ."), Edge("When không còn giờ, tôi thấy báo trống.", DefineEdgeCaseKind.EmptyResult)]));

        Assert.Equal(DefineEdgeCaseKind.Unavailable, Assert.Single(feature.EdgeCases).Kind);
        Assert.DoesNotContain("báo trống", feature.AcceptanceCriteria);
        Assert.Equal(1, report.ExtraEdgeCases);
    }

    [Fact]
    public void AFeatureThatIsNotRequired_HasNoEdgeCase()
    {
        var (feature, report) = Apply(Feature("When tôi nhắn tin, nha sĩ thấy tin nhắn.", AiVerdict.NotRequired,
            edgeCases: Edge("When nha sĩ không trực tuyến, tôi thấy báo chưa trả lời được.")));

        Assert.Equal("- Khi tôi nhắn tin, nha sĩ thấy tin nhắn.", feature.AcceptanceCriteria);
        Assert.Empty(feature.EdgeCases);
        Assert.Equal(1, report.EdgeCasesOnNotRequired);
    }

    [Theory]
    [InlineData("When lịch hẹn đã bị xóa, tôi thấy báo không tìm thấy.")]
    [InlineData("When lịch hẹn đã bị xoá, tôi thấy báo không tìm thấy.")]
    [InlineData("When lịch hẹn đã bị hủy, tôi thấy báo đã hủy.")]
    [InlineData("When lịch hẹn đã bị huỷ, tôi thấy báo đã huỷ.")]
    [InlineData("When the booking was cancelled, I see it is gone.")]
    [InlineData("When the link is invalid, I see an error.")]
    [InlineData("When mã đặt lịch không hợp lệ, tôi thấy báo lỗi.")]
    [InlineData("When ngày khám đã qua, tôi không đặt được.")]
    [InlineData("When the code has expired, I see an error.")]
    [InlineData("When the date has passed, I cannot book.")]
    [InlineData("When the item was DELETED, I see nothing.")]
    public void AnEdgeCaseAboutADataRule_IsDropped(string edge)
    {
        var (feature, report) = Apply(Feature("When tôi đặt lịch, tôi thấy mã.", edgeCases: Edge(edge)));

        Assert.Equal("- Khi tôi đặt lịch, tôi thấy mã.", feature.AcceptanceCriteria);
        Assert.Empty(feature.EdgeCases);
        Assert.Equal(1, report.LeakedEdgeCases);
    }

    // The customer talks about cancelling, whichever way they spell it: an edge case about it is theirs, not a guess.
    [Theory]
    [InlineData("Bệnh nhân đặt lịch và có thể huỷ lịch trước một ngày.")]
    [InlineData("Bệnh nhân đặt lịch và có thể hủy lịch trước một ngày.")]
    public void AnEdgeCaseAboutWhatTheCustomerMentions_IsKept(string visionPrompt)
    {
        var (feature, report) = Apply(
            Feature("When tôi đặt lịch, tôi thấy mã.", edgeCases: Edge("When lịch đã bị hủy, tôi thấy trạng thái đã hủy.")),
            visionPrompt);

        Assert.Single(feature.EdgeCases);
        Assert.Contains("- Khi lịch đã bị hủy", feature.AcceptanceCriteria);
        Assert.Equal(0, report.LeakedEdgeCases);
    }

    [Fact]
    public void AnEdgeCaseAboutWhatACommittedFeatureMentions_IsKept()
    {
        var (feature, _) = Apply(
            Feature("When I book, I see the code.", edgeCases: Edge("When the booking was cancelled, I see it as cancelled.")),
            English,
            "Patients can cancel a booking up to a day before.");

        Assert.Single(feature.EdgeCases);
    }

    // Not in the list: whether an item runs out is the customer's rule only when they keep stock, so it is left alone.
    [Fact]
    public void AnEdgeCaseAboutSomethingSoldOut_IsKept()
    {
        var (feature, _) = Apply(Feature("When tôi gọi món, tôi thấy món trong giỏ.", edgeCases: Edge("When món đã hết, tôi thấy món bị mờ.")));

        Assert.Single(feature.EdgeCases);
    }

    // ---- only counted, never refused ----

    [Fact]
    public void EnglishWordsInAVietnameseProduct_AreCountedButKept()
    {
        var (feature, report) = Apply(Feature("When tôi đặt lịch, the system must show the code."));

        Assert.Equal("- Khi tôi đặt lịch, the system must show the code.", feature.AcceptanceCriteria);
        Assert.Equal(1, report.WrongLanguageLines);
    }

    [Fact]
    public void VietnameseInAnEnglishProduct_IsCountedButKept()
    {
        var (_, report) = Apply(Feature("When I book, tôi thấy mã lịch hẹn."), English);

        Assert.Equal(1, report.WrongLanguageLines);
    }

    [Fact]
    public void TechnicalWords_AreCountedButKept()
    {
        var (feature, report) = Apply(Feature("When the API returns the slots, I see them.", name: "API giờ trống"));

        Assert.Equal("- When the API returns the slots, I see them.", feature.AcceptanceCriteria);
        Assert.Equal(1, report.FeaturesWithTechnicalWords);
    }

    [Fact]
    public void AWordThatOnlyContainsATechnicalWord_IsNotCounted()
    {
        var (_, report) = Apply(Feature("When I open the rapid booking page, I see free slots.", name: "Serverless booking"));

        Assert.Equal(0, report.FeaturesWithTechnicalWords);
    }

    // ---- length ----

    [Fact]
    public void CriteriaLongerThanAdvised_AreCountedButKept()
    {
        var (feature, report) = Apply(Feature("When " + new string('a', 700)));

        Assert.NotEmpty(feature.AcceptanceCriteria);
        Assert.Equal(1, report.TooLong);
    }

    [Fact]
    public void CriteriaTooLongToSave_AreLeftForTheDeveloperToWrite()
    {
        var (feature, report) = Apply(Feature("When " + new string('a', 1200)));

        Assert.Equal(string.Empty, feature.AcceptanceCriteria);
        Assert.Equal(1, report.TooLong);
    }
}
