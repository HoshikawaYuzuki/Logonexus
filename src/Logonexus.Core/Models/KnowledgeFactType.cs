namespace Logonexus.Core.Models;

/// <summary>Classification for grounded knowledge facts and extracted action items.</summary>
public enum KnowledgeFactType
{
    Decision,
    ActionItem,
    Definition,
    Constraint,
    Event,
    Rule,
    Other
}
