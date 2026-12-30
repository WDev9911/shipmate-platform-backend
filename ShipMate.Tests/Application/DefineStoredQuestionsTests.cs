using ShipMate.Application.Ai.Define;

namespace ShipMate.Tests.Application;

public class DefineStoredQuestionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"features\":[]}")]
    [InlineData("{\"clarifying_questions\":null}")]
    public void Read_NothingUsable_IsEmpty(string? raw) => Assert.Empty(DefineClarifyingQuestionRules.Read(raw));

    [Fact]
    public void Read_StoredAnswer_ReturnsCleanedQuestions()
    {
        var questions = DefineClarifyingQuestionRules.Read(
            """{"clarifying_questions":[{"id":"q1","question":" Đặt trước mấy ngày? ","feature_name":"","suggested_answers":["7 ngày"]}]}""");

        var question = Assert.Single(questions);
        Assert.Equal("Đặt trước mấy ngày?", question.Question);
        Assert.Equal(["7 ngày"], question.SuggestedAnswers);
    }
}
