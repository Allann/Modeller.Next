using Modeller.Contexts;
using Modeller.Model;

namespace Modeller.Rendering;

/// <summary>
/// Expands the tokens in a template pack's <c>logicalPath</c>: <c>{projectName}</c>, <c>{definitionName}</c>
/// and <c>{entityName}</c> (the entity that owns a behaviour, so a pack can place the behaviour in that
/// entity's folder).
/// </summary>
public static class OutputPathPattern
{
    private const string EntityNameToken = "{entityName}";

    /// <summary>Returns <see langword="false"/> when the pattern uses <c>{entityName}</c> for a definition that no entity owns.</summary>
    public static bool TryExpand(string pattern, string projectName, SemanticDefinition? definition,
        AuthoredContextRevision revision, IRendererCapability capability, out string path)
    {
        var definitionName = definition is null ? projectName : capability.NameForPath(definition.Name.Value);
        path = pattern
            .Replace("{projectName}", projectName, StringComparison.Ordinal)
            .Replace("{definitionName}", definitionName, StringComparison.Ordinal);
        if (!path.Contains(EntityNameToken, StringComparison.Ordinal)) return true;
        if (definition is not BehaviourDefinition behaviour) return false;

        var entity = revision.Definitions.Single(item => item.Id == behaviour.Entity.TargetId);
        path = path.Replace(EntityNameToken, capability.NameForPath(entity.Name.Value), StringComparison.Ordinal);
        return true;
    }
}
