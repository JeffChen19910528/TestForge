using TestForge.Adapters;
using TestForge.Adapters.DotNet;
using TestForge.Adapters.JavaScript;
using TestForge.Adapters.Python;
using TestForge.Discovery;
using TestForge.Domain;

namespace TestForge.UnitTests;

public class DiscoveryTests
{
    [Fact]
    public void CSharp_scanner_handles_nesting_traits_comments_and_strings()
    {
        var tests = CSharpScanner.Scan("""
            namespace A.B;
            // [Fact] public void Commented() {}
            public class Outer
            {
                string s = "{ [Fact] public void InString() {}";
                public void NotATest() { }
                [Theory]
                [InlineData("}")]
                public async Task<int> Rows(string x) => 1;
                [Category("Integration")]
                public class Inner
                {
                    [Test] public void Deep() { }
                }
                [Fact] public void After() { }
            }
            """, "tests/X.cs").ToList();
        Assert.Equal(["A.B.Outer.Rows", "A.B.Outer+Inner.Deep", "A.B.Outer.After"], tests.Select(t => t.Key));
        Assert.Equal(TestCategory.Integration, tests[1].Category);
        Assert.Equal(TestCategory.Unit, tests[2].Category);
    }

    [Fact]
    public void Python_scanner_respects_framework_rules()
    {
        const string source = """"
            """
            def test_in_docstring(): pass
            """
            import pytest

            @pytest.mark.integration
            def test_marked():
                pass

            class TestGroup:
                def test_method(self):
                    def test_nested(): pass

            class Helper:
                def test_not_collected(self): pass

            class Cases(unittest.TestCase):
                def test_case(self): pass
            """";
        var pytest = PythonAdapter.Scan(source, "test_x.py", "test_x.py", true).ToList();
        Assert.Equal(["test_x.py::test_marked", "test_x.py::TestGroup::test_method", "test_x.py::Cases::test_case"], pytest.Select(t => t.Key));
        Assert.Equal(TestCategory.Integration, pytest[0].Category);
        Assert.Equal(["test_x.Cases.test_case"], PythonAdapter.Scan(source, "test_x.py", "test_x.py", false).Select(t => t.Key));
    }

    [Fact]
    public void JavaScript_scanner_builds_describe_chains()
    {
        var tests = JavaScriptScanner.Scan("""
            // it('commented', () => {})
            describe('outer', () => {
              const o = { a: '}' }
              describe.skip("inner", () => { it('deep', () => {}) })
              test.only(`second`, () => {})
              expect(x.test('not a test'))
            })
            it('top', () => {})
            """, "a.test.tsx", "src/a.test.tsx", false).ToList();
        Assert.Equal(["a.test.tsx::outer > inner > deep", "a.test.tsx::outer > second", "a.test.tsx::top"], tests.Select(t => t.Key));
        Assert.All(tests, t => Assert.Equal(TestCategory.Component, t.Category));
    }

    [Theory]
    [InlineData("tests/integration/test_a.py", "", TestCategory.Integration)]
    [InlineData("tests/App.E2ETests/LoginTests.cs", "", TestCategory.E2E)]
    [InlineData("tests/App.UnitTests/A.cs", "OrderServiceTests", TestCategory.Unit)]
    [InlineData("tests/api/x.py", "UserTests", TestCategory.Api)]
    [InlineData("tests/x.py", "OrderIntegrationTests", TestCategory.Integration)]
    [InlineData("tests/OrderServiceTests.cs", "ApiClientTests", TestCategory.Unit)]
    [InlineData("tests/contest_api_keys/x.py", "", TestCategory.Unit)]
    [InlineData("src/rapid.py", "", TestCategory.Unit)]
    public void Classifier_uses_naming_conventions(string path, string suite, TestCategory expected) =>
        Assert.Equal(expected, Classifier.Classify([], path, suite, TestCategory.Unit).Category);

    [Fact]
    public void Explicit_tag_beats_the_directory_name() =>
        Assert.Equal(TestCategory.Service, Classifier.Classify(["service"], "tests/unit/a.py", "", TestCategory.Unit).Category);

    [Fact]
    public void Scanner_detects_targets_without_executing_anything()
    {
        using var dir = new Temp();
        dir.Write("web/package.json", """{"devDependencies":{"vitest":"1","@playwright/test":"1"},"scripts":{"postinstall":"exit 1"}}""");
        dir.Write("svc/requirements.txt", "flask\npytest\n");
        dir.Write("svc/tests/test_a.py", "def test_a(): pass");
        dir.Write("lib/Lib.Tests.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="NUnit" /></ItemGroup></Project>""");
        dir.Write("broken/package.json", "{ not json");
        dir.Write("lib/node_modules/dep/package.json", """{"devDependencies":{"jest":"1"}}""");
        var scan = ProjectScanner.Scan(dir.Path);
        Assert.Equal(["nunit:lib/Lib.Tests.csproj", "playwright:web", "pytest:svc", "vitest:web"], scan.Targets.Select(t => $"{t.Framework}:{t.Path}").Order());
        Assert.Contains("flask", scan.Dependencies);
        Assert.Contains(scan.Warnings, w => w.Contains("broken/package.json"));
        Assert.Contains(scan.MissingDependencies, m => m.Contains("node_modules is missing"));
        Assert.Contains(scan.MissingDependencies, m => m.Contains("coverlet"));
    }

    [Fact]
    public void Scanner_rejects_a_missing_directory() =>
        Assert.Throws<DirectoryNotFoundException>(() => ProjectScanner.Scan(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));

    private sealed class Temp : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("tf-scan-").FullName;
        public void Write(string relative, string content)
        {
            var file = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
