using System.Globalization;

namespace SupportFlow.Core;

public static class TicketProtocol
{
    public static string Format(long number) => "SF-" + number.ToString("D6", CultureInfo.InvariantCulture);

    public static bool TryParse(string value, out long number)
    {
        number = 0;
        return value.StartsWith("SF-", StringComparison.Ordinal)
            && long.TryParse(value.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out number)
            && number > 0 && Format(number) == value;
    }
}
