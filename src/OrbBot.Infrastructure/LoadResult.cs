namespace OrbBot.Infrastructure;

/// <summary>
/// The outcome of loading something from disk or configuration: a value, or every problem found. Bad input is an
/// expected outcome, so it is returned rather than thrown (spec section 12).
/// </summary>
/// <typeparam name="T">The loaded type.</typeparam>
/// <param name="Value">The loaded value; null when there are errors.</param>
/// <param name="Errors">Actionable messages naming what is wrong and where.</param>
public sealed record LoadResult<T>(T? Value, IReadOnlyList<string> Errors)
    where T : class
{
    /// <summary>Gets whether loading succeeded with no errors.</summary>
    public bool IsSuccess => Value is not null && Errors.Count == 0;
}

/// <summary>Creates <see cref="LoadResult{T}"/> values.</summary>
public static class LoadResult
{
    /// <summary>Creates a successful result.</summary>
    /// <typeparam name="T">The loaded type.</typeparam>
    /// <param name="value">The loaded value.</param>
    /// <returns>A result without errors.</returns>
    public static LoadResult<T> Success<T>(T value)
        where T : class => new(value, []);

    /// <summary>Creates a failed result.</summary>
    /// <typeparam name="T">The type that could not be loaded.</typeparam>
    /// <param name="errors">One or more problems.</param>
    /// <returns>A result without a value.</returns>
    public static LoadResult<T> Failure<T>(IReadOnlyList<string> errors)
        where T : class => new(null, errors);
}
