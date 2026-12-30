using ShipMate.Domain.Enums;

namespace ShipMate.Application.Ai.Define;

/// <summary>What the AI returns for DEFINE, matching define-analysis.schema.json.</summary>
public class DefineAnalysisOutput
{
    public DefinePersona Persona { get; set; } = new();
    public DefineProblemSolutionOutput ProblemSolution { get; set; } = new();
    public List<DefineFeatureOutput> Features { get; set; } = new();
    public List<DefineAnswerUseOutput> AnswerUses { get; set; } = new();
    public List<DefineClarifyingQuestionOutput> ClarifyingQuestions { get; set; } = new();
}

// Which features the AI says an answer reached: their criteria show it, or it cut its own proposal because of it.
public class DefineAnswerUseOutput
{
    public string AnswerId { get; set; } = string.Empty;
    public List<string> FeatureIds { get; set; } = new();
}

// Returned by the AI, and sent back to it as current_persona on a re-analysis.
public class DefinePersona
{
    public string PrimaryPersona { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public List<DefineSupportingRole> SupportingRoles { get; set; } = new();
}

public class DefineSupportingRole
{
    public string Name { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public class DefineProblemSolutionOutput
{
    public string Problem { get; set; } = string.Empty;
    public string Solution { get; set; } = string.Empty;
}

public class DefineFeatureOutput
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Scope { get; set; } = string.Empty;

    // What the user does or sees when the feature works, one line each. After DefineAcceptanceCriteriaRules ran, the
    // text that is saved: those lines and the edge case, each on a line of its own starting with "- ".
    public string AcceptanceCriteria { get; set; } = string.Empty;
    public List<DefineEdgeCaseOutput> EdgeCases { get; set; } = new();

    public List<DefineDataSourceOutput> DataSources { get; set; } = new();

    public FeatureRole Role { get; set; }

    // The prompt no longer asks for a side (a feature is one thing a person does), so this is null; nullable so a
    // missing value is never read as the first side.
    public FeatureLayer? Layer { get; set; }
    public FeatureOrigin Origin { get; set; }
    public DefineAiAssessmentOutput AiAssessment { get; set; } = new();
    public bool PossibleDuplicate { get; set; }
    public string? DuplicateOf { get; set; }
    public string? DuplicateReason { get; set; }
    public bool PersonaConflict { get; set; }
    public string? PersonaConflictReason { get; set; }
    public List<DefineDependencyOutput> DependsOn { get; set; } = new();
}

// What must already be there for a feature to work, and the feature that puts it there (its own id when none).
public class DefineDataSourceOutput
{
    public string Data { get; set; } = string.Empty;
    public string CreatedBy { get; set; } = string.Empty;
    public string FeatureId { get; set; } = string.Empty;
}

public class DefineAiAssessmentOutput
{
    public AiVerdict Verdict { get; set; }
    public string Reason { get; set; } = string.Empty;
}

// The only two kinds of edge case a feature's acceptance criteria may mention. Everything else (limits, deadlines,
// required fields, formats, data rules, deleted or invalid things) is a question for the developer, not a criterion.
public enum DefineEdgeCaseKind
{
    // There is nothing to show yet.
    EmptyResult,

    // It can no longer be used, or someone else has taken it.
    Unavailable
}

public class DefineEdgeCaseOutput
{
    public DefineEdgeCaseKind Kind { get; set; }
    public string Text { get; set; } = string.Empty;
}

public class DefineClarifyingQuestionOutput
{
    public string Id { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;

    // Empty for a question about the whole product.
    public string FeatureName { get; set; } = string.Empty;
    public List<string> SuggestedAnswers { get; set; } = new();

    // Of an open point after the features were written: what the AI took for now.
    public string? Assumption { get; set; }
}

public class DefineDependencyOutput
{
    public string FeatureId { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}
