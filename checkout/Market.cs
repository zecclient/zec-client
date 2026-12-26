using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ZecClient;

internal sealed record Buyer(string Id, string Address, bool Owns);
internal sealed record Order(string Code, long Id, InvoiceTerms Invoice);

internal sealed record Listing(int Item, long Id, long Amount)
{
    internal static Listing Parse(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int item) ||
            !long.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out long id) ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long amount) ||
            item is < 1 or > 999999 || id < 1 || amount is < 1 or > 2100000000000000)
            throw new InvalidDataException();
        return new(item, id, amount);
    }

    static string Key(JsonElement obj, string field)
    {
        var value = obj.GetProperty(field);
        string key = value.ValueKind == JsonValueKind.Number
            ? value.GetInt64().ToString(CultureInfo.InvariantCulture) : value.GetString() ?? "";
        if (key.Length is 0 or > 128 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new InvalidDataException();
        return key;
    }

    static long AmountOf(JsonElement obj, string field)
    {
        var value = obj.GetProperty(field);
        return InvoiceTerms.ParseAmount(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
    }

    internal Buyer Account(JsonElement me)
    {
        var address = me.GetProperty("address").GetString();
        if (address is not {Length: > 20 and <= 512} || !address.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException();
        var owned = me.GetProperty("snarks").EnumerateArray().Any(x =>
            x.GetProperty("collection").GetString() == "main" && x.GetProperty("tokenNumber").GetInt32() == Item);
        return new(Key(me, "accountId"), address, owned);
    }

    internal void Check(JsonElement response)
    {
        var snark = response.GetProperty("snark");
        var listing = response.GetProperty("listing");
        if (snark.GetProperty("collection").GetString() != "main" ||
            snark.GetProperty("tokenNumber").GetInt32() != Item || snark.GetProperty("id").GetInt32() != Item ||
            snark.GetProperty("purged").GetBoolean() || listing.GetProperty("id").GetInt64() != Id ||
            AmountOf(listing, "priceZec") != Amount) throw new InvalidDataException();
    }

    internal string State(JsonElement value, Buyer buyer, Order? prior)
    {
        if (value.GetProperty("listingId").GetInt64() != Id || AmountOf(value, "priceZec") != Amount ||
            value.TryGetProperty("snarkId", out var item) && item.GetInt32() != Item ||
            value.TryGetProperty("buyerAddress", out var dest) && dest.GetString() != buyer.Address ||
            value.TryGetProperty("accountId", out _) && Key(value, "accountId") != buyer.Id ||
            prior != null && (Key(value, "code") != prior.Code || value.GetProperty("id").GetInt64() != prior.Id))
            throw new InvalidDataException();
        return value.GetProperty("status").GetString() ?? throw new InvalidDataException();
    }

    // A delayed balance update must not turn a deposit into a second invoice.
    internal static bool DepositStarted(JsonElement value)
    {
        if (!value.TryGetProperty("depositedZec", out var deposit)) return false;
        var text = deposit.ValueKind == JsonValueKind.String ? deposit.GetString() : deposit.GetRawText();
        return text is not { Length: > 0 and <= 17 } ||
            !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) ||
            amount != 0;
    }

    internal Order Payable(JsonElement value, Buyer buyer, Order? prior, DateTimeOffset now)
    {
        if (buyer.Owns || DepositStarted(value) || State(value, buyer, prior) != "awaiting_deposit" ||
            AmountOf(value, "remainingZec") != Amount ||
            value.TryGetProperty("requiresMemo", out var required) && required.ValueKind != JsonValueKind.False)
            throw new InvalidDataException();
        foreach (string field in new[] { "memo", "depositMemo", "memoHex", "paymentMemo" })
            if (value.TryGetProperty(field, out var memo) && !string.IsNullOrEmpty(memo.GetString()))
                throw new InvalidDataException();

        string stamp = value.GetProperty("expiresAt").GetString() ?? "";
        if (!stamp.EndsWith('Z') && !stamp.EndsWith("+00:00", StringComparison.Ordinal))
            throw new InvalidDataException();
        var invoice = new InvoiceTerms(Item, Id, Amount, value.GetProperty("depositAddress").GetString()!,
            value.GetProperty("expiresAt").GetDateTimeOffset());
        var order = new Order(Key(value, "code"), value.GetProperty("id").GetInt64(), invoice);
        if (order.Id < 1 || !invoice.Fresh(now) || prior != null && prior != order)
            throw new InvalidDataException();
        return order;
    }
}
