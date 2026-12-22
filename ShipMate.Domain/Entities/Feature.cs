using ShipMate.Domain.Common;
using ShipMate.Domain.Enums;

namespace ShipMate.Domain.Entities;

public class Feature : BaseEntity
{
    public Guid ProductDefinitionId { get; set; }
    public ProductDefinition ProductDefinition { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Scope { get; set; }

    // How the team will know the feature is done, in the user's words; null when nobody has written it yet.
    public string? AcceptanceCriteria { get; set; }

    // Role and AI assessment stay null for a committed feature entered before the first AI analysis.
    public FeatureRole? Role { get; set; }

    // Null only for a feature typed in by hand that neither the AI nor the developer has labelled yet.
    public FeatureLayer? Layer { get; set; }

    public FeatureOrigin Origin { get; set; }
    public List<FeatureOrigin> Sources { get; set; } = new();

    public AiVerdict? AiVerdict { get; set; }
    public string? AiReason { get; set; }

    public FeatureStatus Status { get; set; }

    public bool PossibleDuplicate { get; set; }
    public Guid? DuplicateOfId { get; set; }
    public Feature? DuplicateOf { get; set; }
    public string? DuplicateReason { get; set; }

    public bool PersonaConflict { get; set; }
    public string? PersonaConflictReason { get; set; }

    public bool DevDecided { get; set; }

    // LOCK step 1: the AI proposes a 1-5 score, the developer confirms or adjusts it. Both stay null until scored.
    public int? ProposedComplexity { get; set; }
    public int? Complexity { get; set; }

    // Display order; also breaks ties when merging two features of equal origin priority.
    public int Position { get; set; }

    public DateTime? UpdatedAt { get; set; }

    // A null part is left unchanged. A new description, scope or layer means new work, so any complexity score is
    // dropped and the feature must be scored again before Lock; a rename alone keeps it, and so does new acceptance
    // criteria: they say how to check the same work. Blank acceptance criteria clear them.
    public void EditContent(
        string? name, string? description, string? scope, FeatureLayer? layer = null, string? acceptanceCriteria = null)
    {
        if (name is not null)
        {
            Name = name;
        }

        var workChanged = (description is not null && description != Description)
            || (scope is not null && scope != Scope)
            || (layer is not null && layer != Layer);

        if (description is not null)
        {
            Description = description;
        }

        if (scope is not null)
        {
            Scope = scope;
        }

        if (layer is not null)
        {
            Layer = layer;
        }

        if (acceptanceCriteria is not null)
        {
            AcceptanceCriteria = NormalizeAcceptanceCriteria(acceptanceCriteria);
        }

        if (workChanged)
        {
            ProposedComplexity = null;
            Complexity = null;
        }
    }

    public static string? NormalizeAcceptanceCriteria(string? acceptanceCriteria) =>
        string.IsNullOrWhiteSpace(acceptanceCriteria) ? null : acceptanceCriteria.Trim();

    public ICollection<FeatureDependency> Dependencies { get; set; } = new List<FeatureDependency>();
    public ICollection<FeatureChangeLog> ChangeLogs { get; set; } = new List<FeatureChangeLog>();
}
