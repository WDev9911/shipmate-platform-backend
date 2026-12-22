namespace ShipMate.Domain.Constants;

public static class AiAnalysisRunConstraints
{
    public const int ModelMaxLength = 100;
    public const int InstructionMaxLength = 2000;

    // Answers to the AI's clarifying questions, sent back with the next analysis.
    public const int AnsweredQuestionsMaxCount = 5;
    public const int AnsweredQuestionTextMaxLength = 300;
}
