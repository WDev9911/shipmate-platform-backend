using ShipMate.Application.Ai.Define;

namespace ShipMate.Tests.Application;

// BE-2b: the questions the AI asks are kept to what the developer can answer and send back.
public class DefineClarifyingQuestionRulesTests
{
    private static DefineClarifyingQuestionOutput Question(string id, string text, string featureName = "", params string[] answers) =>
        new() { Id = id, Question = text, FeatureName = featureName, SuggestedAnswers = answers.ToList() };

    private static (List<DefineClarifyingQuestionOutput> Kept, int Dropped) Clean(
        IEnumerable<DefineClarifyingQuestionOutput> questions, params string[] answered)
    {
        var output = new DefineAnalysisOutput { ClarifyingQuestions = questions.ToList() };
        var dropped = DefineClarifyingQuestionRules.Clean(output, answered);
        return (output.ClarifyingQuestions, dropped);
    }

    [Fact]
    public void NoQuestions_IsFine()
    {
        var (kept, dropped) = Clean([]);

        Assert.Empty(kept);
        Assert.Equal(0, dropped);
    }

    [Fact]
    public void AtMostFive_AreKept_InTheirOrder()
    {
        var (kept, dropped) = Clean(Enumerable.Range(1, 7).Select(i => Question($"q{i}", $"Câu hỏi {i}?")));

        Assert.Equal(["q1", "q2", "q3", "q4", "q5"], kept.Select(q => q.Id));
        Assert.Equal(2, dropped);
    }

    [Fact]
    public void AQuestionAboutHowItIsBuilt_IsLeftOut_UnlessTheIdeaIsAboutThat()
    {
        DefineAnalysisOutput Asked() => new()
        {
            ClarifyingQuestions =
            [
                Question("q1", "Tin mới duyệt thế nào?", "", "Qua cơ sở dữ liệu", "Qua trang quản trị"),
                Question("q2", "Which API is used?"),
                Question("q3", "Ai xem được số điện thoại?")
            ]
        };

        var rental = Asked();
        Assert.Equal(1, DefineClarifyingQuestionRules.DropTechnical(rental, "Web cho thuê nhà"));
        Assert.Equal(["q1", "q3"], rental.ClarifyingQuestions.Select(q => q.Id));
        Assert.Equal(["Qua trang quản trị"], rental.ClarifyingQuestions[0].SuggestedAnswers);

        var tool = Asked();
        Assert.Equal(0, DefineClarifyingQuestionRules.DropTechnical(tool, "Công cụ quản lý API và cơ sở dữ liệu"));
    }

    [Fact]
    public void TheAssumption_OfAnOpenPoint_SurvivesTheCleaning()
    {
        var open = Question("q1", "Hủy cọc có hoàn tiền không?");
        open.Assumption = " Không hoàn. ";

        var (kept, _) = Clean([open]);

        Assert.Equal("Không hoàn.", Assert.Single(kept).Assumption);
    }

    // The developer sends the question back with the answer, and a question is accepted back up to 300 characters.
    [Fact]
    public void AQuestionTooLongToBeSentBack_OrEmpty_IsLeftOut()
    {
        var (kept, dropped) = Clean([Question("q1", new string('x', 301)), Question("q2", "   "), Question("q3", new string('y', 300))]);

        Assert.Equal(["q3"], kept.Select(q => q.Id));
        Assert.Equal(2, dropped);
    }

    [Fact]
    public void AQuestionTheDeveloperJustAnswered_IsNotAskedAgain()
    {
        var (kept, _) = Clean(
            [Question("q1", "Bệnh nhân có cần tài khoản không?"), Question("q2", "Đặt trước tối đa bao lâu?")],
            "  bệnh nhân có cần tài khoản không? ");

        Assert.Equal(["q2"], kept.Select(q => q.Id));
    }

    [Fact]
    public void SuggestedAnswers_AreTrimmed_ShortAndDistinct_AndAtMostFour()
    {
        var (kept, _) = Clean([Question("q1", "Đặt trước tối đa bao lâu?", "",
            " 7 ngày ", "7 NGÀY", "", new string('x', 60), "14 ngày", "30 ngày", "Không giới hạn", "1 ngày")]);

        Assert.Equal(["7 ngày", "14 ngày", "30 ngày", "Không giới hạn"], Assert.Single(kept).SuggestedAnswers);
    }

    // The developer can always type an answer of their own.
    [Fact]
    public void AQuestionWithoutAnyUsableSuggestion_IsStillKept()
    {
        var (kept, _) = Clean([Question("q1", "Giờ mở cửa là mấy giờ?", "", new string('x', 80))]);

        Assert.Empty(Assert.Single(kept).SuggestedAnswers);
    }

    [Fact]
    public void MissingOrRepeatedIds_GetAFreeOne()
    {
        var (kept, _) = Clean([Question("q2", "A?"), Question("", "B?"), Question("Q2", "C?")]);

        Assert.Equal(["q2", "q1", "q3"], kept.Select(q => q.Id));
    }

    [Fact]
    public void TheFeatureName_IsTrimmed()
    {
        var (kept, _) = Clean([Question("q1", "A?", "  Đặt lịch khám  ")]);

        Assert.Equal("Đặt lịch khám", Assert.Single(kept).FeatureName);
    }
}
