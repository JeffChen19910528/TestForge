using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TestForge.Domain;

namespace TestForge.Adapters.DotNet;

public static class TrxParser
{
    private static readonly XNamespace Ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public static List<NormalizedResult> Parse(string path, out string? runError)
    {
        var doc = CoverageParsers.Load(path);
        if (doc.Root?.Name != Ns + "TestRun") throw new InvalidDataException($"Not a TRX file: {path}");
        var definitions = doc.Descendants(Ns + "UnitTest").ToDictionary(
            u => (string)u.Attribute("id")!,
            u => u.Element(Ns + "TestMethod"));

        var results = doc.Descendants(Ns + "UnitTestResult")
            // Data-driven MSTest results nest their rows; only leaves are real executions.
            .Where(r => r.Element(Ns + "InnerResults") is null)
            .Select(r =>
            {
                var method = definitions.GetValueOrDefault((string)r.Attribute("testId")!);
                var testName = (string)r.Attribute("testName")!;
                var className = ((string?)method?.Attribute("className") ?? "").Split(',')[0];
                var methodName = (string?)method?.Attribute("name") ?? testName;
                var paren = methodName.IndexOf('(');
                if (paren > 0) methodName = methodName[..paren].Trim();
                if (className.Length > 0 && methodName.StartsWith(className + ".")) methodName = methodName[(className.Length + 1)..];
                var output = r.Element(Ns + "Output");
                var error = output?.Element(Ns + "ErrorInfo");
                var message = error?.Element(Ns + "Message")?.Value;
                var stack = error?.Element(Ns + "StackTrace")?.Value;
                var location = Regex.Match(stack ?? "", @" in (.+?):line (\d+)");
                var status = (string?)r.Attribute("outcome") switch
                {
                    "Passed" => TestStatus.Passed,
                    "Failed" => TestStatus.Failed,
                    "NotExecuted" => TestStatus.Skipped,
                    "Timeout" => TestStatus.TimedOut,
                    "Error" or "Aborted" => TestStatus.InfrastructureError,
                    _ => TestStatus.NotRun
                };
                return new NormalizedResult
                {
                    Key = className.Length > 0 ? $"{className}.{methodName}" : methodName,
                    Name = methodName,
                    Suite = className,
                    Status = status,
                    DurationMs = TimeSpan.TryParse((string?)r.Attribute("duration"), CultureInfo.InvariantCulture, out var d) ? d.TotalMilliseconds : 0,
                    ErrorMessage = message,
                    StackTrace = stack,
                    ExceptionType = ExceptionType(message),
                    StdOut = output?.Element(Ns + "StdOut")?.Value,
                    StdErr = output?.Element(Ns + "StdErr")?.Value,
                    SourceLine = location.Success ? int.Parse(location.Groups[2].Value) : null
                };
            }).ToList();

        var summary = doc.Root.Element(Ns + "ResultSummary");
        var aborted = summary?.Descendants(Ns + "Text").Select(t => t.Value)
            .FirstOrDefault(t => t.Contains("aborted", StringComparison.OrdinalIgnoreCase) || t.Contains("host process crashed", StringComparison.OrdinalIgnoreCase));
        runError = aborted;
        return Results.Aggregate(results).ToList();
    }

    private static string? ExceptionType(string? message)
    {
        var m = Regex.Match(message ?? "", @"^(?:Test method \S+ threw exception:\s*)?([A-Za-z_][\w.]*(?:Exception|Error))\b");
        if (m.Success) return m.Groups[1].Value;
        return message is not null && Regex.IsMatch(message, @"^\s*(Assert|Expected)") ? "AssertionFailure" : null;
    }
}
