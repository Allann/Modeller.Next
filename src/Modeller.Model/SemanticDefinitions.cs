using System.Collections.Immutable;

namespace Modeller.Model;

public interface ISemanticConcept
{
    SemanticId Id { get; }
    SemanticName Name { get; }
    SemanticSlug Slug { get; }
    ImmutableArray<string> FormerQualifiedNames { get; }
    SemanticDocumentation? Documentation { get; }
}

public abstract record SemanticDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record FactDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    FactType Type,
    SemanticDocumentation? Documentation = null)
    : SemanticDefinition(Id, Name, Slug, Documentation);

public enum FactType
{
    Truth,
    Text,
    Number,
    Date
}

public sealed record EntityDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    LifecycleDefinition? Lifecycle,
    SemanticDocumentation? Documentation = null)
    : SemanticDefinition(Id, Name, Slug, Documentation)
{
    public ImmutableArray<FieldDefinition> Fields { get; init; } = [];
    public ImmutableArray<RelationshipDefinition> Relationships { get; init; } = [];

    /// <summary>The entity that owns this entity as its DDD aggregate root / consistency
    /// boundary, if declared. <see langword="null"/> means this entity has no declared owner —
    /// it is itself an aggregate root.</summary>
    public SemanticId? OwnerId { get; init; }
}

public sealed record FieldDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    DataType Type,
    bool IsOptional = false,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];

    /// <summary>The entity's own lifecycle stages this field is scoped to, if any. Empty means the field is
    /// present regardless of lifecycle stage (the default for every entity, including one with no lifecycle
    /// at all). Non-empty means this field is meaningful only while the entity is in one of these stages.</summary>
    public ImmutableArray<SemanticId> StageIds { get; init; } = [];
}

public enum RelationshipCardinality { One, Many }

public sealed record RelationshipDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticId TargetId,
    RelationshipCardinality Cardinality,
    bool IsOptional = false,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];

    /// <summary>The entity's own lifecycle stages this relationship is scoped to, if any. See
    /// <see cref="FieldDefinition.StageIds"/>.</summary>
    public ImmutableArray<SemanticId> StageIds { get; init; } = [];
}

public sealed record EnumerationDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    ImmutableArray<EnumerationMember> Members,
    SemanticDocumentation? Documentation = null) : SemanticDefinition(Id, Name, Slug, Documentation);

public sealed record EnumerationMember(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    int Value,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record LifecycleDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    ImmutableArray<LifecycleStage> Stages,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record LifecycleStage(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record RuleDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    ImmutableArray<FactReference> InputFacts,
    ImmutableArray<ConclusionDefinition> Conclusions,
    RuleExpression? Expression = null,
    SemanticDocumentation? Documentation = null)
    : SemanticDefinition(Id, Name, Slug, Documentation);

/// <summary>
/// The parsed form of a rule. The code generator reads it, and a context package compiles it to JDM.
/// Nothing in Modeller evaluates it: the rules runtime executes only the compiled JDM.
/// </summary>
public abstract record RuleExpression;

public sealed record FactExpression(
    FactReference Fact,
    string? TrueFindingCode = null,
    string? FalseFindingCode = null,
    string? MissingFindingCode = null) : RuleExpression;

public sealed record AndExpression(ImmutableArray<RuleExpression> Operands) : RuleExpression;

public sealed record DecisionDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    ImmutableArray<FactReference> InputFacts,
    ImmutableArray<ConclusionDefinition> Conclusions,
    DecisionTable Table,
    SemanticDocumentation? Documentation = null)
    : SemanticDefinition(Id, Name, Slug, Documentation);

/// <summary>
/// The parsed form of a decision table. As with <see cref="RuleExpression"/>, the rules runtime
/// executes only the JDM that a context package compiles from it.
/// </summary>
public sealed record DecisionTable(
    DecisionHitPolicy HitPolicy,
    ImmutableArray<DecisionRow> Rows);

public enum DecisionHitPolicy
{
    Unique
}

public sealed record DecisionRow(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    ImmutableArray<TruthDecisionCondition> Conditions,
    ConclusionReference Conclusion,
    string FindingCode,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record TruthDecisionCondition(
    FactReference Fact,
    bool? Expected,
    string? MissingFindingCode = null);

public sealed record ConclusionDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record BehaviourDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    EntityReference Entity,
    ImmutableArray<OutcomeDefinition> Outcomes,
    ImmutableArray<EffectDefinition> Effects,
    ImmutableArray<EventDefinition> PublishedEvents,
    ImmutableArray<TransitionDefinition> Transitions,
    ImmutableArray<RuleBinding> RuleBindings,
    SemanticDocumentation? Documentation = null)
    : SemanticDefinition(Id, Name, Slug, Documentation);

public sealed record OutcomeDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record EffectDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record EventDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record TransitionDefinition(
    SemanticId Id,
    SemanticName Name,
    SemanticSlug Slug,
    LifecycleReference Lifecycle,
    LifecycleStageReference SourceStage,
    LifecycleStageReference TargetStage,
    OutcomeReference Outcome,
    RuleReference? GuardRule = null,
    SemanticDocumentation? Documentation = null) : ISemanticConcept
{
    public ImmutableArray<string> FormerQualifiedNames { get; init; } = [];
}

public sealed record RuleBinding(
    RuleReference Rule,
    RuleBindingPurpose Purpose,
    ImmutableDictionary<FactReference, FactReference> FactBindings);

public enum RuleBindingPurpose
{
    Requirement,
    Authorization,
    Invariant,
    TransitionGuard,
    Classification,
    Outcome
}
