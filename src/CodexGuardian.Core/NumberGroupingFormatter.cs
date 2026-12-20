using System.Globalization;
using System.Text;

namespace CodexGuardian.Core;

public static class NumberGroupingFormatter
{
    public static string Format(long value, int groupSize)
    {
        if (groupSize is not (3 or 4)) throw new ArgumentOutOfRangeException(nameof(groupSize));
        var raw = value.ToString(CultureInfo.InvariantCulture);
        var negative = raw[0] == '-';
        var digits = negative ? raw[1..] : raw;
        var formatted = new StringBuilder(raw.Length + raw.Length / groupSize);
        if (negative) formatted.Append('-');
        for (var index = 0; index < digits.Length; index++)
        {
            if (index > 0 && (digits.Length - index) % groupSize == 0) formatted.Append(',');
            formatted.Append(digits[index]);
        }
        return formatted.ToString();
    }
}
