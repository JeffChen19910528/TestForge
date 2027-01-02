using System.Linq.Expressions;
using TestForge.Domain;

namespace TestForge.Application;

internal static class ExecutionFilters
{
    /// <summary>
    /// A completed run of everything, in a form the database can evaluate (<see cref="TestExecution.IsFullRun"/> is not a column).
    /// Partial runs cover less by construction, so only these describe a project's coverage.
    /// </summary>
    public static readonly Expression<Func<TestExecution, bool>> CompletedFullRun =
        e => e.State == RunState.Completed && (e.Mode == RunMode.All || e.Mode == RunMode.Regression);
}
