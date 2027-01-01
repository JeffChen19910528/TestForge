using NUnit.Framework;

namespace Example.Tests;

public static class Text
{
    public static string Reverse(string s) => new(s.Reverse().ToArray());
}

[TestFixture]
public class TextTests
{
    [Test]
    public void Reverses() => Assert.That(Text.Reverse("abc"), Is.EqualTo("cba"));

    [TestCase("", "")]
    [TestCase("ab", "ba")]
    public void Reverses_cases(string input, string expected) => Assert.That(Text.Reverse(input), Is.EqualTo(expected));

    [Test]
    public void Intentionally_failing_example() => Assert.That(Text.Reverse("ab"), Is.EqualTo("ab"));

    [Test, Ignore("Demonstrates a skipped test")]
    public void Skipped_example() { }
}
