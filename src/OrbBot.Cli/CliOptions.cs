using System.Globalization;

namespace OrbBot.Cli;

/// <summary>The options of one command line: <c>--name value</c> pairs and <c>--flag</c> switches.</summary>
public sealed class CliOptions
{
    private readonly Dictionary<string, string?> _values;

    private CliOptions(Dictionary<string, string?> values, IReadOnlyList<string> errors)
    {
        _values = values;
        Errors = errors;
    }

    /// <summary>Gets the problems found while reading the command line.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>Reads the options after the command name.</summary>
    /// <param name="args">The arguments after the command.</param>
    /// <param name="valueOptions">Names of options that take a value.</param>
    /// <param name="flagOptions">Names of options that are switches.</param>
    /// <returns>The options, with errors for anything unknown or incomplete.</returns>
    public static CliOptions Parse(IReadOnlyList<string> args, IReadOnlyCollection<string> valueOptions, IReadOnlyCollection<string> flagOptions)
    {
        ArgumentNullException.ThrowIfNull(args);
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var errors = new List<string>();

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                errors.Add($"Unexpected argument '{arg}'. Options look like --name value.");
            }
            else if (flagOptions.Contains(arg[2..]))
            {
                values[arg[2..]] = null;
            }
            else if (valueOptions.Contains(arg[2..]))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    errors.Add($"Option {arg} needs a value.");
                }
                else
                {
                    values[arg[2..]] = args[++i];
                }
            }
            else
            {
                errors.Add($"Unknown option {arg}.");
            }
        }

        return new CliOptions(values, errors);
    }

    /// <summary>Gets a value option.</summary>
    /// <param name="name">The option name without dashes.</param>
    /// <returns>The value, or null when absent.</returns>
    public string? Get(string name) => _values.GetValueOrDefault(name);

    /// <summary>Gets whether a switch or option was given.</summary>
    /// <param name="name">The option name without dashes.</param>
    /// <returns>True when present.</returns>
    public bool Has(string name) => _values.ContainsKey(name);

    /// <summary>Reads a <c>yyyy-MM-dd</c> date option.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="errors">Receives an error when the option is missing or malformed.</param>
    /// <returns>The date, or null when it could not be read.</returns>
    public DateOnly? GetDate(string name, List<string> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        string? text = Get(name);
        if (text is null)
        {
            errors.Add($"--{name} is required (yyyy-MM-dd).");
            return null;
        }

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            errors.Add($"--{name} '{text}' is not a date like 2026-12-22.");
            return null;
        }

        return date;
    }
}
