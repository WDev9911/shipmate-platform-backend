namespace ShipMate.Application.DTOs.ProductDefinitions;

public class AnalyzeProductDefinitionResponse
{
    public ProductDefinitionDto ProductDefinition { get; set; } = new();

    // Warnings for the developer; always empty on a first analysis.
    public List<RemovedDependencyDto> RemovedDependencies { get; set; } = new();

    // What the AI would like the developer to decide; not saved, so only this response has them.
    public List<ClarifyingQuestionDto> ClarifyingQuestions { get; set; } = new();
}

public class ClarifyingQuestionDto
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;

    // Null for a question about the whole product.
    public string? FeatureName { get; set; }
    public List<string> SuggestedAnswers { get; set; } = new();
}
