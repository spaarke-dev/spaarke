using System.Collections;

namespace Spaarke.Dataverse.Ip;

/// <summary>
/// Sequential value equality for the list members of the IP fact records (task 029e, deferred item 2). A host that loads one key twice
/// gets two equal values instead of "two loads disagree" (<see cref="Invariants.ReferenceSnapshot.Builder"/> compares facts with
/// <see cref="object.Equals(object?, object?)"/>): a record compares its list members by reference otherwise.
/// </summary>
internal static class IpValueEquality
{
    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> hold equal elements in the same order (both <c>null</c> is equal).</summary>
    internal static bool ListEquals<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.SequenceEqual(b));

    /// <summary>A hash over the elements of <paramref name="list"/>, in order (consistent with <see cref="ListEquals{T}"/>).</summary>
    internal static int ListHash<T>(IReadOnlyList<T>? list)
    {
        if (list is null)
            return 0;
        var hash = new HashCode();
        foreach (var item in list)
            hash.Add(item);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Whether two values of any shape are equal: a sequence (not a string) element by element, anything else by its own equality.
    /// For <see cref="IpCallerRead{T}"/>, whose value may be a bare list.
    /// </summary>
    internal static bool ValueEquals(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;
        if (a is IEnumerable left and not string && b is IEnumerable right and not string)
            return left.Cast<object?>().SequenceEqual(right.Cast<object?>());
        return a.Equals(b);
    }

    /// <summary>A hash consistent with <see cref="ValueEquals"/>.</summary>
    internal static int ValueHash(object? value)
    {
        if (value is null)
            return 0;
        if (value is IEnumerable items and not string)
        {
            var hash = new HashCode();
            foreach (var item in items)
                hash.Add(item);
            return hash.ToHashCode();
        }

        return value.GetHashCode();
    }
}
