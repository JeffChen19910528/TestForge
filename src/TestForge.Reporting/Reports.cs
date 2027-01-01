using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using TestForge.Analysis;
using TestForge.Domain;

namespace TestForge.Reporting;

public record ReportData(Project Project, TestExecution Execution, IReadOnlyList<TestExecutionItem> Items,
    IReadOnlyList<CoverageResult> Coverage, RegressionReport Regression);

public static class ReportWriter
{
    public static readonly string[] Formats = ["html", "json", "xml", "csv"];

    public static (string Content, string ContentType) Write(ReportData data, string format) => format.ToLowerInvariant() switch
    {
        "html" => (Html(data), "text/html; charset=utf-8"),
        "json" => (Json(data), "application/json"),
        "xml" => (JUnit(data), "application/xml"),
        "csv" => (Csv(data), "text/csv; charset=utf-8"),
        _ => throw new ArgumentException($"Unknown report format '{format}'. Use one of: {string.Join(", ", Formats)}.")
    };

    private static string Json(ReportData d) => JsonSerializer.Serialize(new
    {
        project = new { d.Project.Id, d.Project.Name, d.Project.RootPath, d.Project.Scan.Languages, d.Project.Scan.Targets },
        configuration = d.Project.Settings,
        execution = d.Execution,
        byCategory = ByCategory(d),
        tests = d.Items,
        coverage = d.Coverage,
        regression = d.Regression
    }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });

    private static IEnumerable<object> ByCategory(ReportData d) => d.Items.GroupBy(i => i.Category).OrderBy(g => g.Key).Select(g => new
    {
        category = g.Key.ToString(),
        total = g.Count(),
        passed = g.Count(i => i.Status == TestStatus.Passed),
        failed = g.Count(i => i.Status.IsFailure()),
        skipped = g.Count(i => i.Status == TestStatus.Skipped)
    });

    private static string JUnit(ReportData d)
    {
        // XML 1.0 forbids most control characters, which test output may well contain.
        static string Clean(string? s) => new((s ?? "").Where(c => System.Xml.XmlConvert.IsXmlChar(c)).ToArray());
        var suites = d.Items.GroupBy(i => $"{i.Framework}:{i.Target}").Select(g => new XElement("testsuite",
            new XAttribute("name", Clean(g.Key)),
            new XAttribute("tests", g.Count()),
            new XAttribute("failures", g.Count(i => i.Status == TestStatus.Failed)),
            new XAttribute("errors", g.Count(i => i.Status is TestStatus.InfrastructureError or TestStatus.TimedOut or TestStatus.Cancelled)),
            new XAttribute("skipped", g.Count(i => i.Status is TestStatus.Skipped or TestStatus.NotRun)),
            g.Select(i =>
            {
                var element = new XElement("testcase", new XAttribute("classname", Clean(i.Suite)), new XAttribute("name", Clean(i.Name)),
                    new XAttribute("time", (i.DurationMs / 1000).ToString("F3", CultureInfo.InvariantCulture)));
                var tag = i.Status switch
                {
                    TestStatus.Failed => "failure",
                    TestStatus.InfrastructureError or TestStatus.TimedOut or TestStatus.Cancelled => "error",
                    TestStatus.Skipped or TestStatus.NotRun => "skipped",
                    _ => null
                };
                if (tag is not null) element.Add(new XElement(tag, new XAttribute("message", Clean(i.ErrorMessage)), Clean(i.StackTrace)));
                return element;
            })));
        return new XDocument(new XElement("testsuites", new XAttribute("name", Clean(d.Project.Name)), suites)).ToString();
    }

    private static string Csv(ReportData d)
    {
        static string Cell(object? value)
        {
            var s = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            // Spreadsheets treat these prefixes as formulas.
            if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var b = new StringBuilder("Framework,Target,Category,Suite,Test,Status,DurationMs,Retries,Flaky,ExceptionType,Error\r\n");
        foreach (var i in d.Items)
            b.Append(string.Join(',', new object?[] { i.Framework, i.Target, i.Category, i.Suite, i.Name, i.Status, Math.Round(i.DurationMs, 1), i.RetryCount, i.Flaky, i.ExceptionType, i.ErrorMessage }.Select(Cell))).Append("\r\n");
        return b.ToString();
    }

    private static string Html(ReportData d)
    {
        static string H(object? s) => WebUtility.HtmlEncode(Convert.ToString(s, CultureInfo.InvariantCulture) ?? "");
        static string Percent(double? v) => v is { } p ? p.ToString("F1", CultureInfo.InvariantCulture) + "%" : "unavailable";
        var e = d.Execution;
        var b = new StringBuilder();
        b.Append($$"""
            <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>TestForge report - {{H(d.Project.Name)}}</title>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <style>body{font:14px system-ui,sans-serif;margin:32px;color:#1f2430}table{border-collapse:collapse;width:100%;margin-bottom:24px}
            td,th{border:1px solid #d9dde5;padding:5px 9px;text-align:left;vertical-align:top}th{background:#f3f5f9}pre{white-space:pre-wrap;background:#f6f7f9;padding:10px}
            .Passed{color:#137333}.Failed,.InfrastructureError,.TimedOut{color:#b3261e}.Warning,.NotEvaluated,.Skipped{color:#8a5a00}</style></head><body>
            <h1>TestForge report: {{H(d.Project.Name)}}</h1>
            """);
        void Table(string title, IEnumerable<string> headers, IEnumerable<object?[]> rows)
        {
            var list = rows.ToList();
            b.Append($"<h2>{H(title)}</h2>");
            if (list.Count == 0) { b.Append("<p>None.</p>"); return; }
            b.Append("<table><tr>").Append(string.Concat(headers.Select(h => $"<th>{H(h)}</th>"))).Append("</tr>");
            foreach (var row in list) b.Append("<tr>").Append(string.Concat(row.Select(c => $"<td class=\"{H(c is Enum ? c : "")}\">{H(c)}</td>"))).Append("</tr>");
            b.Append("</table>");
        }
        Table("Project information", ["Property", "Value"], new object?[][]
        {
            ["Root", d.Project.RootPath], ["Languages", string.Join(", ", d.Project.Scan.Languages)], ["Execution ID", e.Id],
            ["Started", e.StartedAt?.ToString("u")], ["Duration", $"{e.DurationMs / 1000:F1} s"], ["State", e.State]
        });
        Table("Execution environment", ["Property", "Value"], e.Environment.Select(kv => new object?[] { kv.Key, kv.Value }));
        Table("Test configuration", ["Property", "Value"], new object?[][]
        {
            ["Mode", e.Mode], ["Categories", e.Request.Categories.Count == 0 ? "all" : string.Join(", ", e.Request.Categories)],
            ["Targets", string.Join("; ", d.Project.Scan.Targets.Select(t => $"{t.Framework} {t.Path}"))],
            ["Timeout", $"{d.Project.Settings.TimeoutSeconds} s"], ["Retries", d.Project.Settings.RetryCount], ["Fingerprint", e.Fingerprint]
        });
        Table("Summary", ["Total", "Passed", "Failed", "Skipped", "Timed out", "Infrastructure errors", "Cancelled", "Not run", "Flaky"],
            [[e.Total, e.Passed, e.Failed, e.Skipped, e.TimedOut, e.Errors, e.Cancelled, e.NotRun, e.Flaky]]);
        Table("Results by category", ["Category", "Total", "Passed", "Failed", "Skipped"], d.Items.GroupBy(i => i.Category).OrderBy(g => g.Key)
            .Select(g => new object?[] { g.Key, g.Count(), g.Count(i => i.Status == TestStatus.Passed), g.Count(i => i.Status.IsFailure()), g.Count(i => i.Status == TestStatus.Skipped) }));

        b.Append("<h2>Failed tests</h2>");
        var failures = d.Items.Where(i => i.Status.IsFailure()).ToList();
        if (failures.Count == 0) b.Append("<p>None.</p>");
        foreach (var f in failures)
            b.Append($"<h3 class=\"{f.Status}\">{H(f.Status)}: {H(f.Key)}</h3><p>{H(f.Framework)} / {H(f.Category)}</p><pre>{H(f.ErrorMessage)}\n{H(f.StackTrace)}</pre>");

        b.Append($"<h2>Coverage</h2><p>Line: {Percent(e.LineCoverage)}; branch: {Percent(e.BranchCoverage)}</p>");
        Table("Coverage by file", ["File", "Lines", "Branches"], d.Coverage.OrderBy(c => c.LinesTotal == 0 ? 1 : (double)c.LinesCovered / c.LinesTotal)
            .Select(c => new object?[] { c.File, $"{c.LinesCovered}/{c.LinesTotal}", $"{c.BranchesCovered}/{c.BranchesTotal}" }));
        var classes = d.Coverage.SelectMany(c => (c.Classes ?? []).Select(k => (c.File, Class: k))).ToList();
        if (classes.Count > 0)
        {
            b.Append($"<p>Classes: {classes.Count(c => c.Class.LinesCovered > 0)} of {classes.Count} have at least one covered line.</p>");
            Table("Coverage by class", ["Class", "File", "Lines"], classes.OrderBy(c => (double)c.Class.LinesCovered / c.Class.LinesTotal)
                .Select(c => new object?[] { c.Class.Name, c.File, $"{c.Class.LinesCovered}/{c.Class.LinesTotal}" }));
        }
        else if (d.Coverage.Count > 0) b.Append("<p>Class coverage: not reported by the coverage tools used.</p>");
        var r = d.Regression;
        Table("Regression comparison", ["Change", "Test", "Detail"],
            r.NewFailures.Select(x => new object?[] { "New failure", x.Key, x.Detail })
                .Concat(r.Fixed.Select(x => new object?[] { "Fixed", x.Key, "" }))
                .Concat(r.NewSkipped.Select(x => new object?[] { "Newly skipped", x.Key, "" }))
                .Concat(r.Slower.Select(x => new object?[] { "Slower", x.Key, x.Detail })));
        if (r.LineCoverageDelta is { } delta) b.Append($"<p>Line coverage change: {delta:+0.0;-0.0;0.0} points.</p>");
        Table($"Quality gate: {e.GateStatus}", ["Rule", "Status", "Detail"], e.GateRules.Select(g => new object?[] { g.Rule, g.Status, g.Detail }));
        Table("Warnings and limitations", ["Message"], e.Warnings.Concat(r.Limitations).Select(w => new object?[] { w }));
        return b.Append("</body></html>").ToString();
    }
}
