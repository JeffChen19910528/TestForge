using TestForge.Api;
using TestForge.Application;
using TestForge.Infrastructure;
using TestForge.Pipelines;

namespace TestForge.UnitTests;

public class PipelineDefinitionTests
{
    private const string Valid = """
        name: demo
        version: 1
        stages:
          - name: build
            jobs:
              - name: compile
                command: echo build
          - name: test
            parallel: true
            jobs:
              - name: unit
                type: test
                category: unit
              - name: api
                type: test
                category: api
          - name: pack
            jobs:
              - name: zip
                command: echo zip
        """;

    [Fact]
    public void Orders_stages_and_parallel_jobs()
    {
        var waves = PipelineParser.Order(PipelineParser.Graph(PipelineParser.Parse(Valid)));
        Assert.Equal(["build/compile", "test/unit,test/api", "pack/zip"], waves.Select(w => string.Join(",", w)));
    }

    [Fact]
    public void Round_trips_through_yaml()
    {
        var again = PipelineParser.Parse(PipelineParser.Serialize(PipelineParser.Parse(Valid)));
        Assert.Equal(3, again.Stages.Count);
        Assert.True(again.Stages[1].Parallel);
        Assert.Null(again.Stages[0].DependsOn);
    }

    [Fact]
    public void An_empty_dependency_list_survives_serialization()
    {
        var definition = PipelineParser.Parse("name: a\nstages:\n - name: s\n   jobs: [{name: j, command: x}]\n - name: t\n   dependsOn: []\n   jobs: [{name: j, command: x}]");
        var again = PipelineParser.Parse(PipelineParser.Serialize(definition));
        Assert.Empty(again.Stages[1].DependsOn!);
        Assert.Single(PipelineParser.Order(PipelineParser.Graph(again)));
    }

    [Theory]
    [InlineData("name: a\nstages: []", "At least one stage")]
    [InlineData("name: a\nstages:\n - name: s\n   jobs:\n    - name: j\n", "needs 'command'")]
    [InlineData("name: a\nunknownKey: 1\nstages: []", "unknownKey")]
    [InlineData("name: a\nstages:\n - name: s\n   dependsOn: [t]\n   jobs: [{name: j, command: x}]\n - name: t\n   dependsOn: [s]\n   jobs: [{name: j, command: x}]", "Circular dependency")]
    [InlineData("name: a\nstages:\n - name: s\n   jobs: [{name: j, command: x, needs: [nope]}]", "unknown job")]
    [InlineData("name: a\nstages:\n - name: s\n   jobs: [{name: j, command: x, workingDirectory: ../..}]", "inside the workspace")]
    [InlineData("name: a\nstages:\n - name: s\n   jobs: [{name: j, command: x, artifacts: [{path: /etc/passwd}]}]", "inside the workspace")]
    [InlineData("name: a\nstages:\n - name: s\n   jobs: [{name: j, command: x, if: 'branch =='}]", "condition")]
    [InlineData("name: a\ntriggers: {schedule: [{cron: '99 * * * *'}]}\nstages:\n - name: s\n   jobs: [{name: j, command: x}]", "cron")]
    public void Rejects_invalid_definitions(string yaml, string expected) =>
        Assert.Contains(expected, Assert.Throws<PipelineInvalidException>(() => PipelineParser.Parse(yaml)).Message);

    [Fact]
    public void Conditions_follow_status_and_values()
    {
        var ok = new ConditionContext(false, false, "main", new Dictionary<string, string> { ["x"] = "1" }, new Dictionary<string, string>());
        var failed = ok with { UpstreamFailed = true };
        Assert.True(Condition.ShouldRun(null, ok));
        Assert.False(Condition.ShouldRun(null, failed));
        Assert.False(Condition.ShouldRun("branch == 'main'", failed));
        Assert.True(Condition.ShouldRun("failure() && branch == 'main'", failed));
        Assert.True(Condition.ShouldRun("always()", failed));
        Assert.True(Condition.ShouldRun("params.x == '1' && !(branch != 'main')", ok));
        Assert.Throws<FormatException>(() => Condition.Evaluate("System.Exit(1)", ok));
    }

    [Fact]
    public void Cron_finds_the_next_local_time()
    {
        var start = new DateTimeOffset(new DateTime(2027, 1, 1, 10, 7, 30, DateTimeKind.Local));
        Assert.True(CronSchedule.TryParse("*/15 * * * *", out var quarter));
        Assert.Equal(new DateTime(2027, 1, 1, 10, 15, 0), quarter.Next(start)!.Value.LocalDateTime);
        Assert.True(CronSchedule.TryParse("30 2 * * 1", out var monday));
        Assert.Equal(new DateTime(2027, 1, 4, 2, 30, 0), monday.Next(start)!.Value.LocalDateTime);
        Assert.False(CronSchedule.TryParse("* * *", out _));
    }

    [Theory]
    [InlineData("src/**/*.cs", "src/a/b/c.cs", true)]
    [InlineData("src/**/*.cs", "src/c.cs", true)]
    [InlineData("src/*.cs", "src/a/c.cs", false)]
    [InlineData("release/*", "release/1.1", true)]
    public void Globs_match_paths(string pattern, string path, bool expected) => Assert.Equal(expected, Glob.Matches(pattern, path));
}

public class ClassCoverageTests
{
    private const string Report = """
        <coverage><sources><source>/p</source></sources><packages><package><classes>
          <class name="N.Calc" filename="a.cs"><lines><line number="1" hits="1"/><line number="2" hits="0"/></lines></class>
          <class name="N.Calc/&lt;Run&gt;d__1" filename="a.cs"><lines><line number="3" hits="2"/></lines></class>
          <class name="N.Unused" filename="a.cs"><lines><line number="9" hits="0"/></lines></class>
        </classes></package></packages></coverage>
        """;

    [Fact]
    public void Classes_come_from_the_report_only_when_it_has_real_ones()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, Report);
            var classes = Assert.Single(TestForge.Adapters.CoverageParsers.Cobertura(file, "/p", withClasses: true)).Classes!;
            Assert.Equal([("N.Calc", 2, 3), ("N.Unused", 0, 1)], classes.Select(c => (c.Name, c.LinesCovered, c.LinesTotal)));
            Assert.Null(Assert.Single(TestForge.Adapters.CoverageParsers.Cobertura(file, "/p")).Classes);
        }
        finally { File.Delete(file); }
    }
}

public class LocalAuthTests
{
    [Fact]
    public void Codes_work_once_sessions_are_signed_and_rotation_revokes_them()
    {
        var home = Directory.CreateTempSubdirectory("tf-auth-").FullName;
        try
        {
            var paths = new AppPaths(home);
            var auth = new LocalAuth(paths, new SecretProtector(paths));
            var token = auth.MasterToken;
            Assert.DoesNotContain(token, File.ReadAllText(Path.Combine(home, "auth.token")));

            var code = auth.CreateLoginCode();
            var session = auth.ExchangeForSession(code)!;
            Assert.Null(auth.ExchangeForSession(code));
            Assert.True(auth.IsAuthorized("Bearer " + session));
            Assert.True(auth.IsAuthorized("Bearer " + token));
            Assert.False(auth.IsAuthorized("Bearer " + session[..^2] + "xx"));
            Assert.False(auth.IsAuthorized("Bearer " + auth.CreateLoginCode()));
            Assert.False(auth.IsAuthorized(null));

            auth.Rotate();
            Assert.False(auth.IsAuthorized("Bearer " + session));
            Assert.False(auth.IsAuthorized("Bearer " + token));
        }
        finally { Directory.Delete(home, true); }
    }
}
