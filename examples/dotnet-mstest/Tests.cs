using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Example.Tests;

[TestClass]
public class MathTests
{
    [TestMethod]
    public void Maximum() => Assert.AreEqual(3, Math.Max(1, 3));

    [DataTestMethod]
    [DataRow(-1, 1)]
    [DataRow(2, 2)]
    public void Absolute(int input, int expected) => Assert.AreEqual(expected, Math.Abs(input));

    [TestMethod]
    public void Intentionally_failing_example() => Assert.AreEqual(2, Math.Min(1, 3));

    [TestMethod, Ignore]
    public void Skipped_example() { }
}
