using Example;
using Xunit;

namespace Example.Tests;

public class CalculatorTests
{
    [Fact]
    public void Adds_two_numbers() => Assert.Equal(5, Calculator.Add(2, 3));

    [Theory]
    [InlineData(10, 2, 5)]
    [InlineData(9, 3, 3)]
    public void Divides(int a, int b, int expected) => Assert.Equal(expected, Calculator.Divide(a, b));

    [Fact]
    public void Division_by_zero_throws() => Assert.Throws<DivideByZeroException>(() => Calculator.Divide(1, 0));

    [Fact]
    public void Intentionally_failing_example() => Assert.Equal(5, Calculator.Add(2, 2));

    [Fact(Skip = "Demonstrates a skipped test")]
    public void Skipped_example() { }

    [Fact]
    [Trait("Category", "Integration")]
    public void Writes_and_reads_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, Calculator.Add(1, 1).ToString());
            Assert.Equal("2", File.ReadAllText(file));
        }
        finally { File.Delete(file); }
    }
}
