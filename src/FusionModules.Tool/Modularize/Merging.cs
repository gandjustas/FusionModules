using System.Numerics;

namespace FusionModules.Tool.Modularize;

/// <summary>
/// The groups of functions as they are after some merges, with what the choice of the next one goes by: for every two groups, the types
/// both reach. A merge changes the row of one group, and only that row is counted again. Counted anew for each step, from every type and
/// every two of its groups, it took two and a half hours on a solution of 12,700 types, the shared ones reached by hundreds of functions.
/// </summary>
internal sealed class Merging
{
    private readonly ConstructionFacts facts;

    /// <summary>The functions of each group; a group is called after its first one, and one joined into another has none.</summary>
    private readonly List<int>[] members;

    /// <summary>The groups that reach each type, in order, by the type's position in <see cref="ConstructionFacts.Tops"/>.</summary>
    private readonly List<int>[] groupsOf;

    /// <summary>The types each group reaches: a bit for each position.</summary>
    private readonly ulong[][] reached;

    /// <summary>The types two groups both reach, by the two.</summary>
    private readonly int[][] shares;

    /// <summary>The modules of the solution, and the declared ones, a group's entries are in: a number for each set of them, -1 for none.</summary>
    private readonly int[] walls;
    private readonly int[] declaredWalls;

    public Merging(ConstructionFacts facts)
    {
        this.facts = facts;
        var count = facts.Functions.Count;
        members = [.. Enumerable.Range(0, count).Select(f => new List<int> { f })];
        groupsOf = [.. facts.Tops.Select(top => facts.FunctionsOf[top].ToList())];
        reached = [.. members.Select(_ => new ulong[(facts.Tops.Count + 63) / 64])];
        for (var t = 0; t < groupsOf.Length; t++)
        {
            foreach (var g in groupsOf[t])
            {
                reached[g][t / 64] |= 1UL << (t % 64);
            }
        }

        shares = [.. members.Select(_ => new int[count])];
        for (var a = 0; a < count; a++)
        {
            for (var b = a + 1; b < count; b++)
            {
                shares[a][b] = shares[b][a] = Common(a, b);
            }
        }

        walls = Numbered(facts.Functions.Select(f => f.Module));

        // The architect's walls: groups whose entries are in different declared modules (.fusionmodules/boundaries.json) are not merged.
        var declared = facts.Analysis.DeclaredOf;
        var declaredBy = facts.Functions.Select(_ => new SortedSet<int>()).ToArray();
        if (declared.Length > 0)
        {
            foreach (var entry in facts.Entries.Where(e => declared[e.Top] >= 0))
            {
                foreach (var f in facts.FunctionsOf[entry.Top])
                {
                    declaredBy[f].Add(declared[entry.Top]);
                }
            }
        }

        declaredWalls = Numbered(declaredBy.Select(set => set.Count == 0 ? null : string.Join('\n', set)));
    }

    /// <summary>The same groups, to go on from apart.</summary>
    public Merging(Merging other)
    {
        facts = other.facts;
        members = [.. other.members.Select(m => m.ToList())];
        groupsOf = [.. other.groupsOf.Select(g => g.ToList())];
        reached = [.. other.reached.Select(r => (ulong[])r.Clone())];
        shares = [.. other.shares.Select(s => (int[])s.Clone())];
        walls = [.. other.walls];
        declaredWalls = [.. other.declaredWalls];
    }

    /// <summary>The groups that reach a type, by its position in <see cref="ConstructionFacts.Tops"/>.</summary>
    public IReadOnlyList<int> GroupsOf(int position) => groupsOf[position];

    /// <summary>The functions of a group.</summary>
    public IReadOnlyList<int> Members(int group) => members[group];

    /// <summary>
    /// The two groups to join next: those that gain the most types no other group reaches (with <paramref name="gainOnly"/>, only a pair
    /// that gains one), then share the most, then make the smaller module; under the ceiling and within one program, never the host's.
    /// Flooring, only a pair one of which holds fewer exclusive types than the floor, by what they share.
    /// Never two groups whose entries are in different modules the solution has already: the solution drew that line
    /// (eShop's Webhooks.API and Catalog.API joined into one vertical of twelve projects).
    /// </summary>
    public (int Into, int From)? Best(bool gainOnly, bool flooring)
    {
        var gain = new Dictionary<(int, int), int>();
        var exclusive = new int[members.Length];
        foreach (var groups in groupsOf)
        {
            if (groups.Count == 1)
            {
                exclusive[groups[0]]++;
            }
            else if (groups.Count == 2)
            {
                gain.AddTo((groups[0], groups[1]), 1);
            }
        }

        (int Gain, int Overlap, int Size, int A, int B)? best = null;
        void Consider(int a, int b, int gained)
        {
            // The larger gain, the larger overlap, the smaller size, then the first: made small, all of them.
            var next = (Gain: flooring ? 0 : -gained, Overlap: -shares[a][b], Size: exclusive[a] + exclusive[b] + gained, a, b);
            if (next.Size <= facts.Ceiling && MayJoin(a, b) && (best is null || next.CompareTo(best.Value) < 0))
            {
                best = next;
            }
        }

        if (!flooring)
        {
            foreach (var ((a, b), gained) in gain)
            {
                Consider(a, b, gained);
            }

            // One that gains a type is before every one that gains none.
            if (best is not null || gainOnly)
            {
                return best is { } gaining ? (gaining.A, gaining.B) : null;
            }
        }

        var live = Enumerable.Range(0, members.Length).Where(g => members[g].Count > 0 && !facts.Functions[g].Host).ToArray();
        for (var i = 0; i < live.Length; i++)
        {
            var (a, row) = (live[i], shares[live[i]]);
            for (var j = i + 1; j < live.Length; j++)
            {
                var b = live[j];
                if (row[b] > 0 && (best is null || row[b] >= -best.Value.Overlap) && (!flooring || Math.Min(exclusive[a], exclusive[b]) < facts.Floor))
                {
                    Consider(a, b, gain.GetValueOrDefault((a, b)));
                }
            }
        }

        return best is { } found ? (found.A, found.B) : null;
    }

    public void Join((int Into, int From) pair)
    {
        var (into, from) = pair;
        members[into].AddRange(members[from]);
        members[from].Clear();
        // Two groups that may join have one set of walls, or one of them has none.
        walls[into] = Math.Max(walls[into], walls[from]);
        declaredWalls[into] = Math.Max(declaredWalls[into], declaredWalls[from]);
        for (var word = 0; word < reached[from].Length; word++)
        {
            for (var bits = reached[from][word]; bits != 0; bits &= bits - 1)
            {
                var groups = groupsOf[(word * 64) + BitOperations.TrailingZeroCount(bits)];
                groups.Remove(from);
                if (groups.BinarySearch(into) is var place and < 0)
                {
                    groups.Insert(~place, into);
                }
            }

            reached[into][word] |= reached[from][word];
        }

        for (var g = 0; g < members.Length; g++)
        {
            shares[from][g] = shares[g][from] = 0;
            if (g != into && members[g].Count > 0)
            {
                shares[into][g] = shares[g][into] = Common(into, g);
            }
        }
    }

    private bool MayJoin(int a, int b) =>
        facts.Functions[a].Program == facts.Functions[b].Program && !facts.Functions[a].Host && !facts.Functions[b].Host
        && (walls[a] < 0 || walls[b] < 0 || walls[a] == walls[b])
        && (declaredWalls[a] < 0 || declaredWalls[b] < 0 || declaredWalls[a] == declaredWalls[b]);

    private int Common(int a, int b)
    {
        var (left, right, count) = (reached[a], reached[b], 0);
        for (var word = 0; word < left.Length; word++)
        {
            count += BitOperations.PopCount(left[word] & right[word]);
        }

        return count;
    }

    /// <summary>A number for each different one of these, -1 for none.</summary>
    private static int[] Numbered(IEnumerable<string?> sets)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        return [.. sets.Select(set => set is null ? -1 : numbers.TryGetValue(set, out var number) ? number : numbers[set] = numbers.Count)];
    }
}
