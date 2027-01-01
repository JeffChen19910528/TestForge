using TestForge.Adapters;
using TestForge.Adapters.DotNet;
using TestForge.Adapters.JavaScript;
using TestForge.Adapters.Python;
using TestForge.Domain;

namespace TestForge.UnitTests;

public sealed class ParserTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tf-unit-").FullName;
    private string Write(string name, string content) { var p = Path.Combine(_dir, name); File.WriteAllText(p, content); return p; }
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Trx_maps_outcomes_and_folds_data_rows()
    {
        var trx = Write("r.trx", """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testId="1" testName="N.C.Rows(a: 1)" outcome="Passed" duration="00:00:00.0100000" />
                <UnitTestResult testId="2" testName="N.C.Rows(a: 2)" outcome="Failed" duration="00:00:00.0200000">
                  <Output><ErrorInfo><Message>System.InvalidOperationException : boom</Message><StackTrace>at N.C.Rows() in C:\x\C.cs:line 12</StackTrace></ErrorInfo></Output>
                </UnitTestResult>
                <UnitTestResult testId="3" testName="Skip" outcome="NotExecuted" />
                <UnitTestResult testId="4" testName="Slow" outcome="Timeout" />
              </Results>
              <TestDefinitions>
                <UnitTest id="1"><TestMethod className="N.C" name="Rows" /></UnitTest>
                <UnitTest id="2"><TestMethod className="N.C" name="Rows" /></UnitTest>
                <UnitTest id="3"><TestMethod className="N.C" name="Skip" /></UnitTest>
                <UnitTest id="4"><TestMethod className="N.C" name="Slow" /></UnitTest>
              </TestDefinitions>
            </TestRun>
            """);
        var results = TrxParser.Parse(trx, out var error).ToDictionary(r => r.Key);
        Assert.Null(error);
        Assert.Equal(3, results.Count);
        var rows = results["N.C.Rows"];
        Assert.Equal(TestStatus.Failed, rows.Status);
        Assert.Equal(30, rows.DurationMs, 3);
        Assert.Equal("System.InvalidOperationException", rows.ExceptionType);
        Assert.Equal(12, rows.SourceLine);
        Assert.Equal(TestStatus.Skipped, results["N.C.Skip"].Status);
        Assert.Equal(TestStatus.TimedOut, results["N.C.Slow"].Status);
    }

    [Fact]
    public void Trx_rejects_other_xml() =>
        Assert.Throws<InvalidDataException>(() => TrxParser.Parse(Write("x.trx", "<nope/>"), out _));

    [Fact]
    public void Cobertura_counts_lines_branches_and_uncovered()
    {
        var xml = Write("c.xml", """
            <!DOCTYPE coverage SYSTEM "http://example.invalid/coverage.dtd">
            <coverage><sources><source>/nowhere</source></sources><packages><package><classes>
              <class filename="a.py"><methods/><lines>
                <line number="1" hits="1"/><line number="2" hits="0"/>
                <line number="3" hits="2" branch="true" condition-coverage="50% (1/2)"/>
              </lines></class>
            </classes></package></packages></coverage>
            """);
        var file = Assert.Single(CoverageParsers.Cobertura(xml, _dir));
        Assert.Equal((2, 3, 1, 2), (file.LinesCovered, file.LinesTotal, file.BranchesCovered, file.BranchesTotal));
        Assert.Equal([2], file.UncoveredLines);
    }

    [Fact]
    public void Lcov_reads_each_record()
    {
        var lcov = Write("lcov.info", "SF:src/a.js\nDA:1,1\nDA:2,0\nBRF:4\nBRH:1\nFNF:2\nFNH:1\nend_of_record\n");
        var file = Assert.Single(CoverageParsers.Lcov(lcov, _dir));
        Assert.Equal("src/a.js", file.File);
        Assert.Equal((1, 2, 1, 4, 1, 2), (file.LinesCovered, file.LinesTotal, file.BranchesCovered, file.BranchesTotal, file.MethodsCovered, file.MethodsTotal));
    }

    [Fact]
    public void Malformed_coverage_is_an_error_not_zero() =>
        Assert.ThrowsAny<Exception>(() => CoverageParsers.Cobertura(Write("bad.xml", "<coverage><"), _dir));

    [Fact]
    public void Python_results_fold_parameters_and_report_collection_errors()
    {
        var json = Write("r.json", """
            {"results":[{"key":"t.py::test_a[1]","status":"Passed","durationMs":1},{"key":"t.py::test_a[2]","status":"Failed","durationMs":2,"errorMessage":"no"}],
             "errors":["u.py: ImportError"]}
            """);
        var run = new AdapterRunResult();
        PythonAdapter.Read(json, run);
        var result = Assert.Single(run.Results);
        Assert.Equal(("t.py::test_a", TestStatus.Failed, 3.0), (result.Key, result.Status, result.DurationMs));
        Assert.Contains("ImportError", run.InfrastructureError);
    }

    [Fact]
    public void Jest_style_json_maps_statuses_and_load_failures()
    {
        var file = Path.Combine(_dir, "a.test.js").Replace("\\", "/");
        var broken = Path.Combine(_dir, "b.test.js").Replace("\\", "/");
        var json = Write("j.json", $$"""
            {"testResults":[
              {"name":"{{file}}","assertionResults":[
                {"ancestorTitles":["s"],"title":"ok","status":"passed","duration":3,"failureMessages":[]},
                {"ancestorTitles":[],"title":"later","status":"todo","failureMessages":[]},
                {"ancestorTitles":["s"],"title":"no","status":"failed","failureMessages":["AssertionError: x\n at a"]}]},
              {"name":"{{broken}}","status":"failed","message":"SyntaxError","assertionResults":[]}]}
            """);
        var run = new AdapterRunResult();
        JavaScriptAdapter.Read(json, _dir, run);
        Assert.Equal(["a.test.js::s > ok", "a.test.js::later", "a.test.js::s > no"], run.Results.Select(r => r.Key));
        Assert.Equal([TestStatus.Passed, TestStatus.Skipped, TestStatus.Failed], run.Results.Select(r => r.Status));
        Assert.Equal("AssertionError", run.Results[2].ExceptionType);
        Assert.Contains("b.test.js", run.InfrastructureError);
    }

    [Fact]
    public void Playwright_missing_browser_is_an_infrastructure_error()
    {
        var root = _dir.Replace("\\", "/");
        var json = Write("p.json", $$$"""
            {"config":{"rootDir":"{{{root}}}"},"suites":[{"title":"a.spec.js","specs":[{"title":"t","file":"a.spec.js","line":3,"tests":[
              {"status":"unexpected","results":[{"status":"failed","duration":5,"error":{"message":"browserType.launch: Executable doesn't exist"}}]}]}]}]}
            """);
        var run = new AdapterRunResult();
        PlaywrightTestAdapter.Read(json, _dir, run);
        Assert.Equal(TestStatus.InfrastructureError, Assert.Single(run.Results).Status);
    }
}
