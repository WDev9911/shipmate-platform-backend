using System.Text.Json.Serialization;
using ShipMate.Domain.Enums;
using ShipMate.Domain.ValueObjects;

namespace ShipMate.Application.Ai.Define;

/// <summary>What DEFINE sends to the AI (spec "Input" schema), serialized with <see cref="AiJson.Options"/>.</summary>
public class DefineAnalysisInput
{
    public string VisionPrompt { get; set; } = string.Empty;
    public List<DefineCommittedFeatureInput> CommittedFeatures { get; set; } = new();

    // Omitted from the JSON when the developer gave none, so the AI input is unchanged in that case.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProjectConstraints? Constraints { get; set; }

    // Re-analysis only (DEFINE step 5b); empty / null on the first analysis.
    public List<DefineExistingFeatureInput> ExistingFeatures { get; set; } = new();
    public DefinePersona? CurrentPersona { get; set; }
    public string? Instruction { get; set; }
    public bool ReassessPersona { get; set; }

    // The developer's answers to the questions of an earlier run; omitted when there are none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DefineAnsweredQuestionInput>? AnsweredQuestions { get; set; }

    // Answers stored from earlier runs, without those answered again now. Context only: no id, no answer_uses.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DefineEarlierAnswerInput>? EarlierAnswers { get; set; }

    // Questions the developer was asked and chose not to answer; omitted when there are none.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SkippedQuestions { get; set; }
}

public class DefineAnsweredQuestionInput
{
    // Given by the backend, so the AI can say in answer_uses what it did with each answer.
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;

    // The feature the question was about; omitted for a question about the whole product.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FeatureName { get; set; }
}

public class DefineEarlierAnswerInput
{
    public string Question { get; set; } = string.Empty;
    public string Answer { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FeatureName { get; set; }
}

public class DefineCommittedFeatureInput
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
}

/// <summary>A feature as it currently stands, so the AI knows what it must keep on a re-analysis.</summary>
public class DefineExistingFeatureInput
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Scope { get; set; }
    public string? AcceptanceCriteria { get; set; }
    public FeatureRole? Role { get; set; }
    public FeatureOrigin Origin { get; set; }
    public FeatureStatus Status { get; set; }
    public AiVerdict? AiVerdict { get; set; }

    // False for everything the developer decided on or that came from their input; the AI must keep those.
    public bool CanRegenerate { get; set; }

    public List<DefineDependencyOutput> DependsOn { get; set; } = new();
}
