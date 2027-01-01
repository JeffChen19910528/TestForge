using System.Text.RegularExpressions;

namespace TestForge.Pipelines;

public record ConditionContext(bool UpstreamFailed, bool Cancelled, string? Branch,
    IReadOnlyDictionary<string, string> Params, IReadOnlyDictionary<string, string> Env);

/// <summary>
/// A deliberately small language: success(), failure(), always(), comparisons with == and != between
/// branch, params.x, env.X and quoted text, combined with !, &amp;&amp;, || and parentheses. Nothing is executed.
/// </summary>
public static partial class Condition
{
    [GeneratedRegex(@"\s*(?:(?<op>==|!=|&&|\|\||!|\(|\))|'(?<text>[^']*)'|(?<word>[A-Za-z_][A-Za-z0-9_.-]*))\s*")]
    private static partial Regex Token();

    /// <summary>Whether a job with this condition runs. Without success/failure/always, a failed upstream skips it.</summary>
    public static bool ShouldRun(string? condition, ConditionContext context) => ShouldRun(context, condition);

    /// <summary>The stage's and the job's condition must both hold; one status function in either allows running after a failure.</summary>
    public static bool ShouldRun(ConditionContext context, params string?[] conditions)
    {
        var given = conditions.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).ToList();
        var explicitStatus = given.Any(c => c.Contains("failure()") || c.Contains("always()") || c.Contains("success()"));
        if (!explicitStatus && (context.UpstreamFailed || context.Cancelled)) return false;
        return given.All(c => Evaluate(c, context));
    }

    public static bool Evaluate(string condition, ConditionContext context)
    {
        var tokens = new List<(string Kind, string Value)>();
        var position = 0;
        while (position < condition.Length)
        {
            var m = Token().Match(condition, position);
            if (!m.Success || m.Index != position || m.Length == 0) throw new FormatException($"unexpected text at position {position + 1}");
            tokens.Add(m.Groups["op"].Success ? ("op", m.Groups["op"].Value) : m.Groups["text"].Success ? ("text", m.Groups["text"].Value) : ("word", m.Groups["word"].Value));
            position += m.Length;
        }
        var i = 0;
        bool Take(string op) { if (i < tokens.Count && tokens[i] == ("op", op)) { i++; return true; } return false; }
        bool Or() { var v = And(); while (Take("||")) { var r = And(); v = v || r; } return v; }
        bool And() { var v = Unary(); while (Take("&&")) { var r = Unary(); v = v && r; } return v; }
        bool Unary()
        {
            if (Take("!")) return !Unary();
            if (Take("(")) { var v = Or(); if (!Take(")")) throw new FormatException("missing )"); return v; }
            if (i >= tokens.Count) throw new FormatException("the condition ends too early");
            if (tokens[i].Kind == "word" && tokens[i].Value is "success" or "failure" or "always")
            {
                var name = tokens[i++].Value;
                if (!Take("(") || !Take(")")) throw new FormatException($"write {name}()");
                return name switch { "success" => !context.UpstreamFailed && !context.Cancelled, "failure" => context.UpstreamFailed, _ => true };
            }
            var left = Value();
            if (Take("==")) return left == Value();
            if (Take("!=")) return left != Value();
            throw new FormatException("expected == or !=");
        }
        string Value()
        {
            if (i >= tokens.Count || tokens[i].Kind == "op") throw new FormatException("expected a value");
            var (kind, value) = tokens[i++];
            if (kind == "text") return value;
            if (value == "branch") return context.Branch ?? "";
            if (value.StartsWith("params.")) return context.Params.GetValueOrDefault(value[7..], "");
            if (value.StartsWith("env.")) return context.Env.GetValueOrDefault(value[4..], "");
            throw new FormatException($"unknown name '{value}'; quote text values");
        }
        var result = Or();
        if (i != tokens.Count) throw new FormatException($"unexpected '{tokens[i].Value}'");
        return result;
    }
}
