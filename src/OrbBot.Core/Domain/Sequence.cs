namespace OrbBot.Core.Domain;

/// <summary>
/// Structural equality for the lists inside domain records. Records compare collections by reference, which would
/// make two identical, deterministic runs look different; this restores value semantics.
/// </summary>
internal static class Sequence
{
    /// <summary>Compares two lists element by element.</summary>
    public static bool Equal<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        ReferenceEquals(left, right) || (left is not null && right is not null && left.SequenceEqual(right));

    /// <summary>Hashes a list from its elements.</summary>
    public static int Hash<T>(IReadOnlyList<T> items)
    {
        var hash = new HashCode();
        foreach (T item in items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}
