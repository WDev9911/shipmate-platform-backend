namespace ShipMate.Application.DTOs.ProductDefinitions;

public class AnalyzeProductDefinitionRequest
{
    // The developer's own request to the AI for this run, e.g. "drop everything about payments".
    public string? Instruction { get; set; }

    // "The persona needs fixing": choose the persona again from all current features (DEFINE step 5).
    public bool ReassessPersona { get; set; }

    // Answers to the clarifying questions of an earlier run; can be sent together with an instruction.
    public List<AnsweredQuestionDto>? AnsweredQuestions { get; set; }

    // Questions the developer chose not to answer: the AI picks for now and lists them as open points.
    public List<string>? SkippedQuestions { get; set; }
}

public class AnsweredQuestionDto
{
    public string Question { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;

    // The feature the question was about; null for a question about the whole product.
    public string? FeatureName { get; set; }
}
