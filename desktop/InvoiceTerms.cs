using System;
using System.Globalization;
using System.IO;

namespace ZecClient;

// Only public item terms and a payment instruction cross the wallet boundary.
// Authentication and the private order lookup code stay in the checkout process.
internal sealed record InvoiceTerms(int Item, long Listing, long Amount, string Address, DateTimeOffset Expires)
{
    internal const byte Accepted = 1, Refused = 0;

    internal string Coins => (Amount / 100000000m).ToString("0.########", CultureInfo.InvariantCulture);

    internal bool Fresh(DateTimeOffset now) => Item is > 0 and <= 999999 && Listing > 0 &&
        Amount is > 0 and <= 2100000000000000 &&
        Address is { Length: > 20 and <= 512 } && Address.StartsWith("u1", StringComparison.Ordinal) &&
        Expires > now.AddSeconds(90) && Expires <= now.AddHours(2);

    internal static long ParseAmount(string? s)
    {
        if (s is not { Length: > 0 and <= 17 }) throw new InvalidDataException();
        int dot = s.IndexOf('.');
        if (dot == 0 || dot == s.Length - 1 || dot >= 0 && s.Length - dot > 9 ||
            !decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var price) ||
            price is <= 0 or > 21000000m) throw new InvalidDataException();
        return checked((long)(price * 100000000m));
    }
}
