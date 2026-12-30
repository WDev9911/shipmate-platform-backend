using ShipMate.Application.Ai.Define;

namespace ShipMate.Application.DTOs.ProductDefinitions;

public class AnalyzeProductDefinitionResponse
{
    public ProductDefinitionDto ProductDefinition { get; set; } = new();

    // Warnings for the developer; always empty on a first analysis.
    public List<RemovedDependencyDto> RemovedDependencies { get; set; } = new();

    // What the AI would like the developer to decide; also returned by GET until the next successful run.
    public List<ClarifyingQuestionDto> ClarifyingQuestions { get; set; } = new();

    // Answers sent with this run that did not reach every criteria they concern; only in this response.
    public List<UnappliedAnswerDto> UnappliedAnswers { get; set; } = new();
}

public class UnappliedAnswerDto
{
    public string Question { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;
    public string? FeatureName { get; set; }

    // Features the developer decided on, whose criteria were left as they are. Empty when no criteria show the answer.
    public List<FeatureReferenceDto> KeptFeatures { get; set; } = new();
}

// What to ask before the first analysis. Nothing of it is stored.
public class DefineQuestionsResponse
{
    public List<ClarifyingQuestionDto> ClarifyingQuestions { get; set; } = new();
}

public class ClarifyingQuestionDto
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;

    // Null for a question about the whole product.
    public string? FeatureName { get; set; }
    public List<string> SuggestedAnswers { get; set; } = new();

    // Set on an open point of an analysis: what the AI took for now. Null on a question still to be answered.
    public string? Assumption { get; set; }

    public static ClarifyingQuestionDto From(DefineClarifyingQuestionOutput question) => new()
    {
        Id = question.Id,
        Question = question.Question,
        FeatureName = question.FeatureName.Length == 0 ? null : question.FeatureName,
        SuggestedAnswers = question.SuggestedAnswers,
        Assumption = question.Assumption
    };
}
