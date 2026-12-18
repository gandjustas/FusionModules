using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>An entity and the contexts that hold a set of it.</summary>
internal sealed record EntityFact(int Entity, List<int> Contexts);

/// <summary>
/// What data the code holds. The source says what a context's <c>DbSet&lt;E&gt;</c> and an
/// <c>IEntityTypeConfiguration&lt;E&gt;</c> name; a context's model in the inventory says every entity,
/// configured in OnModelCreating too. Where a model was read it is the truth, and the source adds what
/// no model had; without one the source is all there is.
/// </summary>
internal static class DataFacts
{
    public static List<EntityFact> Entities(CodeGraph graph, InventoryDocument? inventory)
    {
        var facts = new SortedDictionary<int, List<int>>();
        List<int> At(int entity) => facts.TryGetValue(entity, out var contexts) ? contexts : facts[entity] = [];

        var types = graph.TypesByName();
        int? Type(string name) => types.TryGetValue(CodeGraph.Normalize(name), out var list) && list.Count == 1 ? list[0] : null;

        foreach (var context in inventory?.Hosts.SelectMany(host => host.Runtime?.DbContexts ?? []) ?? [])
        {
            foreach (var entity in context.Model?.Entities ?? [])
            {
                if (Type(entity.Name) is not { } node)
                {
                    continue;
                }

                var contexts = At(node);
                if (Type(context.Type) is { } contextNode && !contexts.Contains(contextNode))
                {
                    contexts.Add(contextNode);
                }
            }
        }

        foreach (var (context, entity) in graph.EntitySets)
        {
            if (!At(entity).Contains(context))
            {
                At(entity).Add(context);
            }
        }

        // An entity only a configuration names is an entity still: its context is the model's to say.
        foreach (var (_, entity) in graph.EntityConfigurations)
        {
            At(entity);
        }

        return [.. facts.Select(pair => new EntityFact(pair.Key, pair.Value))];
    }
}
