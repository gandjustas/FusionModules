using System.Runtime.InteropServices;

namespace FusionModules.Tool;

/// <summary>The dictionary and sequence steps the tool takes over and over, each with one lookup and the order its callers already had.</summary>
internal static class Collections
{
    /// <summary>The value of <paramref name="key"/>, a new one added when there is none: the list or the set a key collects into.</summary>
    public static TValue GetOrNew<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key)
        where TKey : notnull
        where TValue : class, new() =>
        CollectionsMarshal.GetValueRefOrAddDefault(dictionary, key, out _) ??= new TValue();

    /// <summary>Adds <paramref name="amount"/> to what is counted for <paramref name="key"/>.</summary>
    public static void AddTo<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, TValue amount)
        where TKey : notnull
        where TValue : struct, System.Numerics.IAdditionOperators<TValue, TValue, TValue> =>
        CollectionsMarshal.GetValueRefOrAddDefault(dictionary, key, out _) += amount;

    /// <summary>Counts one more for <paramref name="key"/>.</summary>
    public static void Increment(this SortedDictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    /// <summary>An array of <paramref name="count"/> items, each <paramref name="value"/>.</summary>
    public static T[] Filled<T>(int count, T value)
    {
        var items = new T[count];
        Array.Fill(items, value);
        return items;
    }

    /// <summary>The middle of the values: the middle one, or the mean of the two in the middle; null when there are none.</summary>
    public static double? Median<T>(this IEnumerable<T> values)
        where T : System.Numerics.INumber<T>
    {
        var sorted = values.Select(v => double.CreateChecked(v)).Order().ToList();
        if (sorted.Count == 0)
        {
            return null;
        }

        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>The place of each item in the sequence, from 0.</summary>
    public static Dictionary<T, int> ToPositions<T>(this IEnumerable<T> items)
        where T : notnull =>
        items.Index().ToDictionary(p => p.Item, p => p.Index);
}
