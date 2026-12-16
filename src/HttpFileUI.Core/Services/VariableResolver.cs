using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>Everything a request's <c>{{...}}</c> can refer to.</summary>
public sealed class VariableContext
{
    public IReadOnlyDictionary<string, FileVariable> FileVariables { get; init; } = new Dictionary<string, FileVariable>();

    public IReadOnlyDictionary<string, EnvValue> Environment { get; init; } = new Dictionary<string, EnvValue>();

    public string? EnvironmentName { get; init; }

    public string? EnvironmentDirectory { get; init; }

    public ISecretResolver? Secrets { get; init; }

    /// <summary>The last exchange of a named request in the same file.</summary>
    public Func<string, Exchange?> NamedExchange { get; init; } = _ => null;

    /// <summary><c>$processEnv</c>.</summary>
    public Func<string, string?> ProcessEnvironment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary><c>$dotenv</c>: the .env file next to (or above) the .http file.</summary>
    public Func<string, string?> DotEnv { get; init; } = _ => null;

    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// Replaces <c>{{...}}</c> the way Visual Studio does: file variables (defined above the request; they win), then the
/// selected environment (with <c>$shared</c> and secret providers), dynamic variables (<c>$guid</c>, <c>$randomInt</c>,
/// <c>$datetime</c>, <c>$localDatetime</c>, <c>$timestamp</c>, <c>$processEnv</c>, <c>$dotenv</c>) and request
/// variables (<c>{{login.response.body.$.token}}</c>). Unknown names are collected as errors and left as written.
/// </summary>
public sealed partial class VariableResolver(VariableContext context)
{
    private const int MaxDepth = 16;
    private readonly List<string> _errors = [];
    private readonly HashSet<string> _secretValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UsedVariable> _used = new(StringComparer.Ordinal);
    private readonly Stack<string> _resolving = new();
    private readonly Dictionary<string, string> _secretCache = new(StringComparer.Ordinal);

    [GeneratedRegex(@"\{\{(.*?)\}\}", RegexOptions.Singleline)]
    private static partial Regex PlaceholderRegex();

    public IReadOnlyList<string> Errors => _errors;

    public IReadOnlySet<string> SecretValues => _secretValues;

    public IReadOnlyList<UsedVariable> Used => [.. _used.Values];

    public string Resolve(string text) => Resolve(text, 0);

    private string Resolve(string text, int depth)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{", StringComparison.Ordinal))
        {
            return text;
        }

        return PlaceholderRegex().Replace(text, match => Lookup(match.Groups[1].Value.Trim(), depth) ?? match.Value);
    }

    private string? Lookup(string expression, int depth)
    {
        if (expression.Length == 0)
        {
            return null;
        }

        if (depth > MaxDepth)
        {
            AddError($"{{{{{expression}}}}} goes too deep (a variable that refers to itself?).");
            return null;
        }

        if (expression.StartsWith('$'))
        {
            return Dynamic(expression);
        }

        if (context.FileVariables.TryGetValue(expression, out var fileVariable))
        {
            return WithCycleCheck(expression, () =>
            {
                var value = Resolve(fileVariable.Value, depth + 1);
                Use(expression, value, $"file, line {fileVariable.Line + 1}", IsSecretDerived(value));
                return value;
            });
        }

        if (context.Environment.TryGetValue(expression, out var envValue))
        {
            if (envValue.Secret is { } secret)
            {
                return Secret(expression, secret);
            }

            return WithCycleCheck(expression, () =>
            {
                var value = Resolve(envValue.Text ?? string.Empty, depth + 1);
                Use(expression, value, envValue.Source, IsSecretDerived(value));
                return value;
            });
        }

        if (RequestVariables.TryParse(expression, out var name, out var response, out var part, out var selector))
        {
            if (context.NamedExchange(name) is not { } exchange)
            {
                AddError($"{{{{{expression}}}}}: send the request named \"{name}\" first.");
                return null;
            }

            try
            {
                var value = RequestVariables.Evaluate(exchange, response, part, selector);
                Use(expression, value, $"response of \"{name}\"", false);
                return value;
            }
            catch (InvalidOperationException ex)
            {
                AddError($"{{{{{expression}}}}}: {ex.Message}.");
                return null;
            }
        }

        AddError(context.EnvironmentName is null
            ? $"Unknown variable {{{{{expression}}}}} (no environment selected)."
            : $"Unknown variable {{{{{expression}}}}} in environment \"{context.EnvironmentName}\".");
        return null;
    }

    private string? WithCycleCheck(string name, Func<string?> resolve)
    {
        if (_resolving.Contains(name))
        {
            AddError($"{{{{{name}}}}} refers to itself.");
            return null;
        }

        _resolving.Push(name);
        try
        {
            return resolve();
        }
        finally
        {
            _resolving.Pop();
        }
    }

    private string? Secret(string name, SecretReference secret)
    {
        if (_secretCache.TryGetValue(name, out var cached))
        {
            return cached;
        }

        if (context.Secrets is null)
        {
            AddError($"{{{{{name}}}}} is a secret ({secret.Provider}) and secrets can't be read here.");
            return null;
        }

        try
        {
            var value = context.Secrets.Resolve(secret, context.EnvironmentDirectory);
            _secretCache[name] = value;
            if (value.Length > 0)
            {
                _secretValues.Add(value);
            }

            Use(name, value, $"secret ({secret.Provider})", true);
            return value;
        }
        catch (SecretException ex)
        {
            AddError($"{{{{{name}}}}}: {ex.Message}");
            return null;
        }
    }

    private bool IsSecretDerived(string value) => _secretValues.Any(s => value.Contains(s, StringComparison.Ordinal));

    private void Use(string name, string value, string source, bool isSecret) =>
        _used[name] = new UsedVariable(name, value, source, isSecret);

    private void AddError(string error)
    {
        if (!_errors.Contains(error))
        {
            _errors.Add(error);
        }
    }

    // ------------------------------------------------------------------ dynamic variables

    private string? Dynamic(string expression)
    {
        var args = Tokenize(expression);
        var name = args[0];
        var rest = args.Skip(1).ToList();
        try
        {
            var value = name switch
            {
                "$guid" or "$uuid" => Guid.NewGuid().ToString(),
                "$randomInt" => RandomInt(rest),
                "$timestamp" => ApplyOffset(context.Clock.GetUtcNow(), rest).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                "$datetime" => FormatDate(context.Clock.GetUtcNow(), rest, utc: true),
                "$localDatetime" => FormatDate(context.Clock.GetUtcNow().ToOffset(context.Clock.LocalTimeZone.GetUtcOffset(context.Clock.GetUtcNow())), rest, utc: false),
                "$processEnv" => EnvLookup(rest, context.ProcessEnvironment, "environment variable"),
                "$dotenv" => EnvLookup(rest, context.DotEnv, ".env value"),
                _ => throw new FormatException($"unknown dynamic variable {name}"),
            };
            Use(expression, value, "dynamic", false);
            return value;
        }
        catch (FormatException ex)
        {
            AddError($"{{{{{expression}}}}}: {ex.Message}.");
            return null;
        }
    }

    private static string RandomInt(List<string> args)
    {
        if (args.Count == 0)
        {
            return Random.Shared.Next().ToString(CultureInfo.InvariantCulture);
        }

        if (args.Count == 2 && int.TryParse(args[0], CultureInfo.InvariantCulture, out var min)
                            && int.TryParse(args[1], CultureInfo.InvariantCulture, out var max) && max > min)
        {
            return Random.Shared.Next(min, max).ToString(CultureInfo.InvariantCulture);
        }

        throw new FormatException("use $randomInt or $randomInt min max");
    }

    private static string EnvLookup(List<string> args, Func<string, string?> lookup, string what)
    {
        if (args.Count != 1)
        {
            throw new FormatException("give one name");
        }

        var name = args[0].TrimStart('%');
        return lookup(name) ?? throw new FormatException($"{what} {name} isn't set");
    }

    private static string FormatDate(DateTimeOffset now, List<string> args, bool utc)
    {
        var format = args.Count > 0 ? args[0] : "iso8601";
        var time = ApplyOffset(now, args.Skip(1).ToList());
        return format switch
        {
            "rfc1123" => time.ToString("r", CultureInfo.InvariantCulture),
            "iso8601" => utc
                ? time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                : time.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            _ => time.ToString(format, CultureInfo.InvariantCulture),
        };
    }

    /// <summary><c>number unit</c>: ms, s, m, h, d, w, M (months) or y.</summary>
    private static DateTimeOffset ApplyOffset(DateTimeOffset time, List<string> args)
    {
        if (args.Count == 0)
        {
            return time;
        }

        if (args.Count != 2 || !int.TryParse(args[0], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount))
        {
            throw new FormatException("the offset must be a number and a unit (ms, s, m, h, d, w, M, y)");
        }

        return args[1] switch
        {
            "ms" => time.AddMilliseconds(amount),
            "s" => time.AddSeconds(amount),
            "m" => time.AddMinutes(amount),
            "h" => time.AddHours(amount),
            "d" => time.AddDays(amount),
            "w" => time.AddDays(7 * amount),
            "M" => time.AddMonths(amount),
            "y" => time.AddYears(amount),
            _ => throw new FormatException($"unknown offset unit \"{args[1]}\" (ms, s, m, h, d, w, M, y)"),
        };
    }

    /// <summary>Splits on spaces, keeping "quoted" and 'quoted' parts together (without the quotes).</summary>
    internal static List<string> Tokenize(string text)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        foreach (var c in text)
        {
            if (quote is not null)
            {
                if (c == quote)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
