using CodexGuardian.Core;

namespace CodexGuardian.Tests;

public class NumberGroupingFormatterTests
{
    [Theory]
    [InlineData(549066891, 4, "5,4906,6891")]
    [InlineData(549066891, 3, "549,066,891")]
    [InlineData(608, 4, "608")]
    [InlineData(-12345, 4, "-1,2345")]
    public void FormatsUsingSelectedGroupSize(long value, int groupSize, string expected) =>
        Assert.Equal(expected, NumberGroupingFormatter.Format(value, groupSize));
}
