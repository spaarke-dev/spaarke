using Spaarke.Rules.Validation;

namespace Spaarke.Rules.Cli;

/// <summary>
/// The arguments of one command, parsed by hand (ADR-029: no argument-parsing package). One optional positional argument (the
/// content folder), value options (<c>--name value</c>, repeatable) and flags (<c>--name</c>). Every command declares the options it
/// accepts; anything else is a usage error.
/// </summary>
internal sealed class CliArguments
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);

    private CliArguments()
    {
    }

    /// <summary>The content folder given on the command line, or null.</summary>
    public string? ContentFolder { get; private set; }

    /// <summary>True when the flag <paramref name="name"/> (with its dashes) was given.</summary>
    public bool Has(string name) => _flags.Contains(name);

    /// <summary>The values of the option <paramref name="name"/>, in the order given; empty when it was not given.</summary>
    public IReadOnlyList<string> Values(string name) => _values.TryGetValue(name, out var list) ? list : [];

    /// <summary>The single value of the option <paramref name="name"/> (the last one given), or null.</summary>
    public string? Value(string name) => _values.TryGetValue(name, out var list) ? list[^1] : null;

    /// <summary>
    /// Parses <paramref name="args"/>. Returns null and fills <paramref name="error"/> when an option is unknown, a value is missing or
    /// more than one positional argument is given.
    /// </summary>
    public static CliArguments? Parse(IReadOnlyList<string> args, IReadOnlySet<string> valueOptions, IReadOnlySet<string> flags, out string error)
    {
        var parsed = new CliArguments();
        error = string.Empty;
        for (var i = 0; i < args.Count; i++)
        {
            var argument = args[i];
            if (flags.Contains(argument))
            {
                parsed._flags.Add(argument);
            }
            else if (valueOptions.Contains(argument))
            {
                if (i + 1 >= args.Count)
                {
                    error = "The option '" + argument + "' needs a value.";
                    return null;
                }

                if (!parsed._values.TryGetValue(argument, out var list))
                {
                    parsed._values[argument] = list = [];
                }

                list.Add(args[++i]);
            }
            else if (argument.StartsWith('-'))
            {
                error = "Unknown option '" + argument + "'.";
                return null;
            }
            else if (parsed.ContentFolder is null)
            {
                parsed.ContentFolder = argument;
            }
            else
            {
                error = "Unexpected argument '" + argument + "': the content folder is already '" + parsed.ContentFolder + "'.";
                return null;
            }
        }

        return parsed;
    }

    /// <summary>The validation stage named by <c>--stage</c> (<c>load</c> or <c>publish</c>), or <paramref name="fallback"/> when it was not given.</summary>
    public RuleValidationStage? Stage(RuleValidationStage fallback, out string error)
    {
        error = string.Empty;
        switch (Value("--stage"))
        {
            case null:
                return fallback;
            case "load":
                return RuleValidationStage.Load;
            case "publish":
                return RuleValidationStage.Publish;
            case var other:
                error = "--stage must be 'load' or 'publish', not '" + other + "'.";
                return null;
        }
    }
}
