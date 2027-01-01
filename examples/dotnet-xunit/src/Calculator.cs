namespace Example;

public static class Calculator
{
    public static int Add(int a, int b) => a + b;

    public static int Divide(int a, int b)
    {
        if (b == 0) throw new DivideByZeroException();
        return a / b;
    }

    public static string Sign(int a) => a > 0 ? "positive" : a < 0 ? "negative" : "zero";
}
