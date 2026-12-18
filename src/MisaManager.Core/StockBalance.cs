using System.Globalization;
using System.Text.RegularExpressions;

namespace MisaManager.Core;

/// <summary>Quantities of one kind of goods in different units: kg, tấn and packs whose name states their weight.</summary>
public static partial class StockUnits
{
    private static readonly string Kilogram = ItemCatalogStore.NameKey("kg");
    private static readonly string Ton = ItemCatalogStore.NameKey("Tấn");
    private static readonly HashSet<string> Packs = new[] { "Gói", "Bao", "Túi" }.Select(ItemCatalogStore.NameKey).ToHashSet(StringComparer.Ordinal);

    public static bool IsKilogram(string? unit) => ItemCatalogStore.NameKey(unit) == Kilogram;
    public static bool IsTon(string? unit) => ItemCatalogStore.NameKey(unit) == Ton;

    /// <summary>Kilograms in one <paramref name="unit"/>: 1 for kg, 1000 for tấn, the stated weight of a pack ("Newcate 2.5WP - 1kg" by Gói).</summary>
    public static decimal? KilogramsPer(string? unit, string? name)
    {
        var key = ItemCatalogStore.NameKey(unit);
        if (key == Kilogram) return 1;
        if (key == Ton) return 1000;
        if (!Packs.Contains(key)) return null;
        var weights = WeightToken().Matches(TextKey.Canonical(name))
            .Select(match => decimal.Parse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture))
            .Where(weight => weight > 0).Distinct().ToArray();
        return weights.Length == 1 ? weights[0] : null;
    }

    /// <summary>
    /// Units of <paramref name="item"/> in one <paramref name="unit"/> of goods named <paramref name="name"/>: 1 for its main unit,
    /// MISA's registered ratio for a conversion unit (MISA converts with it), otherwise by weight; null when not convertible.
    /// </summary>
    public static decimal? Factor(string? unit, string? name, ItemCatalogEntry item)
    {
        if (ItemCatalogStore.NameKey(unit) == ItemCatalogStore.NameKey(item.Unit)) return 1;
        if (!WrongWeightRate(item) && RegisteredRate(item, unit) is { } rate) return rate;
        return KilogramsPer(unit, name) is { } from && KilogramsPer(item.Unit, item.Name) is { } to ? from / to : null;
    }

    /// <summary>MISA registers kg on a tấn item (or the reverse) with a ratio other than 1000, e.g. "1 kg = 1 tấn".</summary>
    public static bool WrongWeightRate(ItemCatalogEntry item)
        => (IsTon(item.Unit) && IsKilogram(item.ConversionUnit) || IsKilogram(item.Unit) && IsTon(item.ConversionUnit))
            && RegisteredRate(item, item.ConversionUnit) is { } rate && rate != KilogramsPer(item.ConversionUnit, null) / KilogramsPer(item.Unit, null);

    /// <summary>Main units per one <paramref name="unit"/> when MISA registers it as the item's conversion unit with a ratio.</summary>
    public static decimal? RegisteredRate(ItemCatalogEntry item, string? unit)
    {
        if (item.ConversionRate <= 0 || ItemCatalogStore.NameKey(unit) is not { Length: > 0 } key
            || ItemCatalogStore.NameKey(item.ConversionUnit) != key) return null;
        return item.ConversionOperation.Trim() == "*" ? item.ConversionRate : 1m / item.ConversionRate;
    }

    /// <summary>MISA accepts <paramref name="unit"/> on the item as is: its main unit or a registered conversion unit.</summary>
    public static bool Registered(ItemCatalogEntry item, string? unit)
    {
        var key = ItemCatalogStore.NameKey(unit);
        return key == ItemCatalogStore.NameKey(item.Unit) || item.ConversionUnit
            .Split([',', ';', '|', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(value => ItemCatalogStore.NameKey(value) == key);
    }

    /// <summary>"25kg", "50 Kg", "1,2kg" in canonical text.</summary>
    [GeneratedRegex(@"(?<![\p{Nd}.])(\p{Nd}+(?:\.\p{Nd}+)?)\s*KG(?![\p{L}\p{Mn}])", RegexOptions.CultureInvariant)]
    internal static partial Regex WeightToken();
}

/// <summary>
/// Which catalog codes are the same goods. Tier 1 (<see cref="SameItemKey"/>): equal after dropping the "Phân (bón)" prefix, a
/// short note in brackets (distributor or maker "(ĐN)", "(Nifit)", "(ĐN Nicotex)", packaging "(BM-BV)"), a trailing short tag
/// ("-TN", "PET-M") and, for goods counted by weight, the bag size ("(Bao 25kg)" = "(Bao 50kg)"). Tier 2 (<see cref="Similar"/>):
/// the same numbers with near-equal wording ("Newcat"/"Newcate", "Fuamy"/"Fu-army", "PET"/"PEPA"), used only when tier 1 runs out.
/// </summary>
public static partial class ItemFamilies
{
    // A longer note ("ĐN - chai tím - nhãn tím - nước trong") describes a variant, so it stays part of the name.
    private const int NoteWords = 2;
    // Nutrient marks ending a fertilizer name ("NPK 16-16-8-TE") are part of the product, not a tag.
    private static readonly HashSet<string> KeptTags = new[] { "TE", "S", "N", "P", "K", "MG", "CA", "ZN", "B", "BO", "CU", "FE", "MN", "SI" }
        .Select(TextKey.Canonical).ToHashSet(StringComparer.Ordinal);

    public static string SameItemKey(string? name, string? unit) => Profile(name, unit).Key;

    /// <summary>Same numbers (sizes, concentrations, NPK ratios) and unit kind, with one name's words inside the other's or a 1–2 letter spelling difference.</summary>
    public static bool Similar(string? leftName, string? leftUnit, string? rightName, string? rightUnit)
        => Similar(Profile(leftName, leftUnit), Profile(rightName, rightUnit));

    public static ItemProfile Profile(string? name, string? unit)
    {
        var (numbers, words, weight) = Parts(name, unit, NoteWords);
        var key = string.Join(".", numbers) + "|" + string.Join(" ", words.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            + "|" + (weight ? "W" : ItemCatalogStore.NameKey(unit));
        var (looseNumbers, looseWords, _) = Parts(name, unit, int.MaxValue);
        return new(key, looseNumbers, looseWords, weight, ItemCatalogStore.NameKey(unit));
    }

    public static bool Similar(ItemProfile left, ItemProfile right)
    {
        if (left.Weight != right.Weight || !left.Weight && left.Unit != right.Unit) return false;
        if (left.Numbers.Length == 0 || !left.Numbers.SequenceEqual(right.Numbers, StringComparer.Ordinal)) return false;
        if (left.Words.Length == 0 || right.Words.Length == 0) return false;
        var (small, large) = left.Words.Length <= right.Words.Length ? (left.Words, right.Words) : (right.Words, left.Words);
        if (small.ToHashSet(StringComparer.Ordinal).IsSubsetOf(large)) return true;
        var (a, b) = (string.Concat(left.Words), string.Concat(right.Words));
        var distance = Distance(a, b);
        return distance <= 2 && distance * 5 <= Math.Min(a.Length, b.Length);
    }

    private static (string[] Numbers, string[] Words, bool Weight) Parts(string? name, string? unit, int noteWords)
    {
        var weight = StockUnits.KilogramsPer(unit, name) is not null;
        var text = TextKey.Canonical(name);
        if (weight) text = StockUnits.WeightToken().Replace(text, " ");
        // Innermost brackets first: a short note without numbers goes, anything else stays as plain words.
        for (var previous = ""; previous != text;)
        {
            previous = text;
            text = Bracket().Replace(text, match =>
            {
                var inner = match.Groups[1].Value;
                return !inner.Any(char.IsDigit) && ItemCatalogStore.ItemWords(inner).Words.Length <= noteWords ? " " : " " + inner + " ";
            });
        }
        for (var tag = TrailingTag().Match(text); tag.Success && !KeptTags.Contains(tag.Groups[1].Value); tag = TrailingTag().Match(text))
            text = text[..tag.Index];
        var (numbers, words) = ItemCatalogStore.ItemWords(text);
        return (numbers, words, weight);
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }

    [GeneratedRegex(@"\(([^()]*)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Bracket();

    [GeneratedRegex(@"\s*-\s*((?:\p{L}\p{Mn}*){1,3})\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingTag();
}

/// <summary>Tier-1 <see cref="Key"/> and the numbers/words <see cref="ItemFamilies.Similar(ItemProfile, ItemProfile)"/> compares.</summary>
public sealed record ItemProfile(string Key, string[] Numbers, string[] Words, bool Weight, string Unit);

public enum StockAllocationKind
{
    /// <summary>The code the name matches, which has the stock.</summary>
    Matched,
    /// <summary>Code written in the invoice Excel ("Mã hàng").</summary>
    Fixed,
    /// <summary>Another code of the same goods (tier 1), e.g. an original code still holding opening stock.</summary>
    Family,
    /// <summary>A code with near-equal name (tier 2), because the same-goods codes ran out.</summary>
    Similar,
    /// <summary>Covered only by goods bought after the sale date: stock is negative until then.</summary>
    Borrowed,
    /// <summary>No code of these goods has enough stock, even counting later purchases.</summary>
    Shortage,
    /// <summary>No catalog code at all: the tool would create one with no stock.</summary>
    Unmatched,
    /// <summary>The sales line is excluded because no compatible code has enough stock at the sale date.</summary>
    Skipped = 7,
    /// <summary>The code (and unit when MISA converted it) of the same line in the reference MISA data file.</summary>
    Reference = 8
}

/// <param name="MatchedCode">Code chosen from the name alone (what the tool did before balancing).</param>
/// <param name="Name">Name, unit, quantity and unit price to enter for <paramref name="Code"/>; converted when its unit differs.</param>
/// <param name="StockQuantity">Quantity in the main unit of <paramref name="Code"/>.</param>
/// <param name="Missing">Stock the code lacked at the sale date (Borrowed/Shortage/Skipped).</param>
/// <param name="NewItem">
/// <paramref name="Code"/> is a provisional "(mới n)" for goods bought without a catalog code: the sales file leaves the code empty
/// and carries the purchase name so MISA gets the code the purchase import creates.
/// </param>
public sealed record StockLineAssignment(string InvoiceId, string LineId, string InvoiceNumber, DateOnly Date,
    string SourceName, string SourceUnit, decimal SourceQuantity, decimal? SourceUnitPrice, string? MatchedCode, string? Code,
    string Name, string Unit, decimal Quantity, decimal? UnitPrice, decimal StockQuantity, StockAllocationKind Kind, decimal Missing = 0,
    bool NewItem = false)
{
    public bool CodeChanged => !string.Equals(Code, MatchedCode, StringComparison.OrdinalIgnoreCase);
    public bool Converted => Unit != SourceUnit || Quantity != SourceQuantity;
}

/// <param name="Missing">Goods invoices dated within the reference data that it does not hold.</param>
/// <param name="Unpaired">Lines of referenced invoices without a line of the same quantity there.</param>
public sealed record ReferencePurchasePlan(IReadOnlyList<StockLineAssignment> Lines, IReadOnlyList<InvoiceDocument> Missing,
    IReadOnlyList<string> Unpaired);

public sealed record StockCodeBalance(string Code, string Name, string Unit, decimal Opening, decimal Received, decimal Issued,
    decimal Lowest, DateOnly? LowestOn)
{
    public decimal Closing => Opening + Received - Issued;
}

public sealed record StockBalancePlan(DateOnly? From, IReadOnlyList<StockLineAssignment> Sales, IReadOnlyList<StockCodeBalance> Codes,
    IReadOnlyList<IReadOnlyList<ItemCatalogEntry>> Families, IReadOnlyList<string> Warnings, int Purchases, int UnresolvedPurchases)
{
    public IReadOnlyList<StockCodeBalance> NegativeCodes => [.. Codes.Where(code => code.Lowest < 0)];
}

/// <summary>
/// Chooses the code of every sales line so that no code's stock goes negative: opening stock, then purchases, minus sales, day by day.
/// Codes still holding stock at the start of the period are sold first until they run out (the line's own code first when it is
/// one), then the other codes of the same goods (smallest code first), then near-equal names. A line is never split: it goes to the
/// first code that can cover it entirely. Purchases keep the code the tool gives them, so they must be entered first.
/// With reference data (a finished MISA data file, <see cref="ReferenceVoucherStore"/>) every line of an invoice found there takes
/// the code, unit and quantity MISA holds for it instead; only the other lines are chosen as above.
/// </summary>
public static class StockBalancer
{
    private const decimal Tolerance = 0.000001m;

    public static StockBalancePlan Plan(ItemCatalogStore catalog, IReadOnlyList<OpeningStockEntry> opening, DateOnly? from,
        IEnumerable<InvoiceDocument> purchases, IEnumerable<InvoiceDocument> sales, IReadOnlyList<ReferenceVoucher>? reference = null)
    {
        var warnings = new List<string>();
        var referencePurchases = reference is { Count: > 0 } ? new ReferenceCodes(reference, purchase: true) : null;
        var referenceSales = reference is { Count: > 0 } ? new ReferenceCodes(reference, purchase: false) : null;
        var items = catalog.Snapshot().GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        var byCode = items.ToDictionary(item => item.Code, StringComparer.OrdinalIgnoreCase);
        var missingReferenceCodes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        // A reference code missing from the loaded catalog still counts, under the name and unit MISA holds for it.
        ItemCatalogEntry ReferenceItem(ReferenceLine line)
        {
            var known = byCode.GetValueOrDefault(line.Code);
            if (known is { Name.Length: > 0 }) return known;
            missingReferenceCodes.Add(line.Code);
            return byCode[line.Code] = new ItemCatalogEntry(line.Code, line.Name, known?.Unit is { Length: > 0 } unit ? unit : line.Unit);
        }
        var openingQuantity = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var missingOpening = new List<string>();
        foreach (var entry in opening.Where(entry => entry.Code.Trim().Length > 0))
        {
            var code = entry.Code.Trim();
            if (entry.Quantity < -Tolerance)
            {
                warnings.Add($"Bỏ qua tồn đầu kỳ âm của mã {code}: {entry.Quantity.ToString("0.###", CultureInfo.InvariantCulture)} {entry.Unit.Trim()}.");
                continue;
            }
            if (byCode.TryGetValue(code, out var item))
            {
                var sourceUnit = entry.Unit.Trim();
                var factor = sourceUnit.Length == 0 ? 1m : StockUnits.Factor(sourceUnit, entry.Name, item);
                if (factor is null)
                {
                    warnings.Add($"Bỏ qua tồn đầu kỳ mã {code}: ĐVT '{entry.Unit}' không quy đổi được sang ĐVT '{item.Unit}'.");
                    continue;
                }
                openingQuantity[code] = openingQuantity.GetValueOrDefault(code) + entry.Quantity * factor.Value;
                if (sourceUnit.Length > 0 && ItemCatalogStore.NameKey(entry.Unit) != ItemCatalogStore.NameKey(item.Unit))
                    warnings.Add($"Mã {code}: ĐVT tồn đầu kỳ '{entry.Unit}' khác ĐVT chính trong danh mục '{item.Unit}'.");
                continue;
            }
            openingQuantity[code] = openingQuantity.GetValueOrDefault(code) + entry.Quantity;
            missingOpening.Add(code);
            byCode[code] = new ItemCatalogEntry(code, entry.Name, entry.Unit);
            items.Add(byCode[code]);
        }
        if (missingOpening.Count > 0)
            warnings.Add($"{missingOpening.Count} mã có tồn đầu kỳ nhưng không có trong danh mục mã hàng đã nạp ({List(missingOpening)}): "
                + "xuất lại danh mục từ MISA và nạp lại.");
        foreach (var item in items.Where(StockUnits.WrongWeightRate))
            warnings.Add($"Mã {item.Code} '{item.Name}': MISA quy đổi 1 {item.ConversionUnit} = "
                + $"{(item.ConversionOperation.Trim() == "*" ? item.ConversionRate : 1m / item.ConversionRate).ToString("0.######", CultureInfo.InvariantCulture)} "
                + $"{item.Unit} (tỷ lệ {item.ConversionRate.ToString(CultureInfo.InvariantCulture)}, đúng phải là 1000). "
                + $"Tool đã đổi các dòng bán {item.ConversionUnit} của mã này sang {item.Unit} (chia/nhân 1000) để MISA không quy đổi sai; "
                + "nên sửa tỷ lệ trong MISA vì hóa đơn nhập thẳng bằng " + item.ConversionUnit + " vẫn bị tính sai.");

        // ---- purchases: stock arrives on the code the tool enters it under ----
        // Goods without a catalog code get the code the purchase import will create; until then they are tracked as "(mới n)".
        var receipts = new List<(DateOnly Date, string Code, decimal Quantity)>();
        var unresolved = new List<string>();
        var newItems = new Dictionary<string, ItemCatalogEntry>(StringComparer.Ordinal);
        var before = 0;
        var purchaseCount = 0;
        foreach (var invoice in purchases)
        {
            if (DateOf(invoice) is not { } date) continue;
            if (from is { } start && date < start) { before++; continue; }
            purchaseCount++;
            var referenced = referencePurchases?.Match(invoice);
            foreach (var line in invoice.Lines.Where(line => line.Quantity > 0))
            {
                if (referenced?.GetValueOrDefault(line.LineId) is { } bought)
                {
                    receipts.Add((date, ReferenceItem(bought).Code, bought.StockQuantity));
                    continue;
                }
                var code = line.ItemCode.Trim();
                var item = code.Length > 0 ? byCode.GetValueOrDefault(code) : Match(line);
                if (item is null && code.Length == 0 && line.Name.Trim().Length > 0)
                {
                    unresolved.Add($"{line.Name.Trim()} ({line.Unit.Trim()})");
                    var key = ItemCatalogStore.NameKey(line.Name) + "\u0001" + ItemCatalogStore.NameKey(line.Unit);
                    if (!newItems.TryGetValue(key, out item))
                    {
                        item = new ItemCatalogEntry($"(mới {newItems.Count + 1})", line.Name.Trim(), line.Unit.Trim());
                        newItems[key] = item;
                        byCode[item.Code] = item;
                        items.Add(item);
                    }
                }
                if (item is null) { unresolved.Add($"{line.Name.Trim()} ({line.Unit.Trim()})"); continue; }
                if (StockUnits.Factor(line.Unit, line.Name, item) is not { } factor)
                {
                    warnings.Add($"Mua vào HĐ {invoice.Identity.Number}: '{line.Name}' ĐVT '{line.Unit}' không quy đổi được sang ĐVT '{item.Unit}' của mã {item.Code}.");
                    continue;
                }
                receipts.Add((date, item.Code, line.Quantity!.Value * factor));
            }
        }
        if (unresolved.Count > 0)
            warnings.Add($"{unresolved.Count} dòng mua vào chưa có mã trong danh mục ({List(unresolved.Distinct(StringComparer.Ordinal))}): "
                + "đã tính tồn dưới mã mới tạm \"(mới n)\"; dòng bán dùng hàng này để trống mã và ghi tên theo hóa đơn mua để MISA dùng đúng mã "
                + "tool tạo khi nhập mua vào. Nên nhập hóa đơn mua vào trước rồi nạp lại danh mục mã hàng.");
        bool IsNew(ItemCatalogEntry item) => newItems.ContainsValue(item);
        bool Original(ItemCatalogEntry item) => openingQuantity.GetValueOrDefault(item.Code) > 0;
        var profiles = items.ToDictionary(item => item.Code, item => ItemFamilies.Profile(item.Name, item.Unit), StringComparer.OrdinalIgnoreCase);
        var families = items.GroupBy(item => profiles[item.Code].Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToArray(),
            StringComparer.Ordinal);

        ItemCatalogEntry? Match(InvoiceLine line)
        {
            try { return catalog.Find(line.Name, line.Unit, allowKgToTon: true) is { } found ? byCode.GetValueOrDefault(found.Code) ?? found : null; }
            catch (AutomationException) { return null; }
        }

        var available = new Dictionary<string, decimal>(openingQuantity, StringComparer.OrdinalIgnoreCase);
        var issues = new List<(DateOnly Date, string Code, decimal Quantity)>();

        var lines = new List<(InvoiceDocument Invoice, InvoiceLine Line, int Index, DateOnly Date)>();
        foreach (var invoice in sales)
        {
            if (DateOf(invoice) is not { } date) continue;
            if (from is { } start && date < start) { before++; continue; }
            lines.AddRange(invoice.Lines.Select((line, index) => (invoice, line, index, date)).Where(entry => entry.line.Quantity > 0));
        }
        if (before > 0)
            warnings.Add($"Bỏ qua {before} hóa đơn trước ngày tồn đầu kỳ {from:dd/MM/yyyy}.");
        lines = [.. lines.OrderBy(entry => entry.Date).ThenBy(entry => NumberOrder(entry.Invoice.Identity.Number))
            .ThenBy(entry => entry.Invoice.Identity.Number, StringComparer.Ordinal).ThenBy(entry => entry.Index)];
        // Paired in entry order: a voucher entered for "1550+1889" goes to the earlier invoice.
        var held = new Dictionary<(string Invoice, string Line), ReferenceLine>();
        if (referenceSales is not null)
            foreach (var invoice in lines.Select(entry => entry.Invoice).DistinctBy(invoice => invoice.InvoiceId))
                foreach (var (lineId, match) in referenceSales.Match(invoice)) held[(invoice.InvoiceId, lineId)] = match;
        var arrivals = receipts.OrderBy(receipt => receipt.Date).ToArray();
        var next = 0;
        var skippedSales = new List<string>();
        var assignments = new List<StockLineAssignment>();
        foreach (var (invoice, line, _, date) in lines)
        {
            for (; next < arrivals.Length && arrivals[next].Date <= date; next++)
                available[arrivals[next].Code] = available.GetValueOrDefault(arrivals[next].Code) + arrivals[next].Quantity;
            var quantity = line.Quantity!.Value;
            StockLineAssignment Assign(ItemCatalogEntry? matched, ItemCatalogEntry item, Entry entry, StockAllocationKind kind)
            {
                available[item.Code] = Math.Max(0, available.GetValueOrDefault(item.Code) - entry.StockQuantity);
                issues.Add((date, item.Code, entry.StockQuantity));
                var name = EnteredName(line, matched, item);
                return new(invoice.InvoiceId, line.LineId, invoice.Identity.Number, date, line.Name, line.Unit, quantity, line.UnitPrice,
                    matched?.Code, item.Code, name, entry.Unit, entry.Quantity, entry.UnitPrice, entry.StockQuantity, kind,
                    0, IsNew(item));
            }

            StockLineAssignment Skip(ItemCatalogEntry? matched, decimal missing)
            {
                var fixedCode = line.ItemCode.Trim();
                var matchedCode = matched?.Code ?? (fixedCode.Length == 0 ? null : fixedCode);
                skippedSales.Add($"HĐ {invoice.Identity.Number}: {line.Name.Trim()} ({line.Unit.Trim()}) {quantity.ToString("0.###", CultureInfo.InvariantCulture)}");
                return new(invoice.InvoiceId, line.LineId, invoice.Identity.Number, date, line.Name, line.Unit, quantity, line.UnitPrice,
                    matchedCode, null, line.Name, line.Unit, 0, null, 0, StockAllocationKind.Skipped, missing > Tolerance ? missing : 0);
            }

            if (held.GetValueOrDefault((invoice.InvoiceId, line.LineId)) is { } heldLine)
            {
                assignments.Add(Assign(Match(line), ReferenceItem(heldLine), ReferenceEntry(line, heldLine), StockAllocationKind.Reference));
                continue;
            }
            var fixedCode = line.ItemCode.Trim();
            var own = fixedCode.Length > 0 ? byCode.GetValueOrDefault(fixedCode) : Match(line);
            var profile = ItemFamilies.Profile(line.Name, line.Unit);
            var ownProfile = own is null ? null : profiles.GetValueOrDefault(own.Code) ?? ItemFamilies.Profile(own.Name, own.Unit);
            var keys = new HashSet<string>(StringComparer.Ordinal) { profile.Key };
            if (ownProfile is not null) keys.Add(ownProfile.Key);
            var family = Ordered(keys.SelectMany(key => families.GetValueOrDefault(key) ?? []).Append(own).OfType<ItemCatalogEntry>()
                .DistinctBy(item => item.Code, StringComparer.OrdinalIgnoreCase), own, Original);
            var similar = Ordered(items.Where(item => !family.Any(member => string.Equals(member.Code, item.Code, StringComparison.OrdinalIgnoreCase))
                && (ItemFamilies.Similar(profile, profiles[item.Code])
                    || ownProfile is not null && ItemFamilies.Similar(ownProfile, profiles[item.Code]))), own, Original);
            var options = family.Select(item => (Item: item, Entry: EntryFor(line, item), Kind: StockAllocationKind.Family))
                .Concat(similar.Select(item => (Item: item, Entry: EntryFor(line, item), Kind: StockAllocationKind.Similar)))
                .Where(option => option.Entry is not null).Select(option => (option.Item, Entry: option.Entry!, option.Kind)).ToArray();
            var chosen = options.Where(option => available.GetValueOrDefault(option.Item.Code) + Tolerance >= option.Entry.StockQuantity)
                .Select(option => (option.Item, option.Entry, Kind: fixedCode.Length > 0 && string.Equals(option.Item.Code, fixedCode, StringComparison.OrdinalIgnoreCase)
                    ? StockAllocationKind.Fixed
                    : string.Equals(option.Item.Code, own?.Code, StringComparison.OrdinalIgnoreCase)
                        ? StockAllocationKind.Matched : option.Kind))
                .Cast<(ItemCatalogEntry Item, Entry Entry, StockAllocationKind Kind)?>().FirstOrDefault();
            if (chosen is { } pick)
            {
                assignments.Add(Assign(own, pick.Item, pick.Entry, pick.Kind));
                continue;
            }
            var missing = options.Length == 0
                ? quantity
                : options.Min(option => Math.Max(0, option.Entry.StockQuantity - available.GetValueOrDefault(option.Item.Code)));
            assignments.Add(Skip(own, missing));
        }
        if (missingReferenceCodes.Count > 0)
            warnings.Add($"{missingReferenceCodes.Count} mã trong dữ liệu MISA mẫu chưa có trong danh mục mã hàng đã nạp "
                + $"({List(missingReferenceCodes)}): xuất lại danh mục từ MISA và nạp lại.");
        if (skippedSales.Count > 0)
            warnings.Add($"Bỏ qua {skippedSales.Count} dòng bán ra vì không đủ tồn thực có tại ngày bán hoặc không quy đổi được ({List(skippedSales)}).");
        var balances = Balances(byCode, openingQuantity, receipts, issues, opening);
        var groups = families.Values.Where(group => group.Length > 1)
            .Select(group => (IReadOnlyList<ItemCatalogEntry>)group.OrderBy(item => item.Code, ItemCatalogStore.CodeOrder).ToArray())
            .OrderBy(group => group[0].Code, ItemCatalogStore.CodeOrder).ToArray();
        return new(from, assignments, balances, groups, warnings, purchaseCount, unresolved.Count);
    }

    private sealed record Entry(string Unit, decimal Quantity, decimal? UnitPrice, decimal StockQuantity);

    /// <summary>
    /// The line entered under <paramref name="item"/>. MISA takes the line's own unit when it is registered on the item and the
    /// tool converts Kg to Tấn itself; any other unit is rewritten to the item's main unit, provided the quantity stays exact.
    /// </summary>
    private static Entry? EntryFor(InvoiceLine line, ItemCatalogEntry item)
    {
        if (StockUnits.Factor(line.Unit, line.Name, item) is not { } factor || factor <= 0) return null;
        var quantity = line.Quantity!.Value;
        var stock = quantity * factor;
        // A wrong kg/tấn ratio in MISA would convert the registered unit wrongly: enter the main unit instead.
        if (!StockUnits.WrongWeightRate(item)
            && (StockUnits.Registered(item, line.Unit) || StockUnits.IsKilogram(line.Unit) && StockUnits.IsTon(item.Unit)))
            return new(line.Unit, quantity, line.UnitPrice, stock);
        if (decimal.Round(stock, 3) != stock) return null;
        var price = line.UnitPrice is { } unitPrice ? unitPrice / factor : (decimal?)null;
        return new(item.Unit, stock, price is { } value ? decimal.Round(value, 4) : null, stock);
    }

    /// <summary>
    /// The line as MISA holds it in the reference data: the invoice's own unit and price when MISA kept them, otherwise MISA's
    /// unit, quantity and price (250 kg entered as 0,25 Tấn).
    /// </summary>
    private static Entry ReferenceEntry(InvoiceLine line, ReferenceLine held)
    {
        if (ItemCatalogStore.NameKey(line.Unit) == ItemCatalogStore.NameKey(held.Unit) && line.Quantity == held.Quantity)
            return new(line.Unit, held.Quantity, line.UnitPrice, held.StockQuantity);
        var price = held.UnitPrice != 0 ? held.UnitPrice
            : line.AmountBeforeTax is { } amount && held.Quantity != 0 ? decimal.Round(amount / held.Quantity, 4) : line.UnitPrice;
        return new(held.Unit, held.Quantity, price, held.StockQuantity);
    }

    private static ItemCatalogEntry[] Ordered(IEnumerable<ItemCatalogEntry> items, ItemCatalogEntry? own, Func<ItemCatalogEntry, bool> original)
    {
        var all = items.OrderBy(item => item.Code, ItemCatalogStore.CodeOrder).ToArray();
        bool Own(ItemCatalogEntry item) => own is not null && string.Equals(item.Code, own.Code, StringComparison.OrdinalIgnoreCase);
        var originals = all.Where(original).ToArray();
        var others = all.Where(item => !original(item)).ToArray();
        // Within each tier the line's own code comes first; tiers keep opening stock ahead of new purchases.
        return [.. originals.Where(Own), .. originals.Where(item => !Own(item)), .. others.Where(Own), .. others.Where(item => !Own(item))];
    }

    private static IReadOnlyList<StockCodeBalance> Balances(IReadOnlyDictionary<string, ItemCatalogEntry> byCode,
        IReadOnlyDictionary<string, decimal> opening, IEnumerable<(DateOnly Date, string Code, decimal Quantity)> receipts,
        IEnumerable<(DateOnly Date, string Code, decimal Quantity)> issues, IReadOnlyList<OpeningStockEntry> openingRows)
    {
        var moves = receipts.Select(receipt => (receipt.Date, receipt.Code, Delta: receipt.Quantity, Order: 0))
            .Concat(issues.Select(issue => (issue.Date, issue.Code, Delta: -issue.Quantity, Order: 1)))
            .GroupBy(move => move.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderBy(move => move.Date).ThenBy(move => move.Order).ToArray(), StringComparer.OrdinalIgnoreCase);
        return opening.Keys.Concat(moves.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(code => code, ItemCatalogStore.CodeOrder)
            .Select(code =>
            {
                var start = opening.GetValueOrDefault(code);
                var (balance, lowest, lowestOn) = (start, start, (DateOnly?)null);
                foreach (var day in (moves.GetValueOrDefault(code) ?? []).GroupBy(move => move.Date))
                {
                    balance += day.Sum(move => move.Delta);
                    if (balance < lowest) (lowest, lowestOn) = (balance, day.Key);
                }
                var item = byCode.GetValueOrDefault(code);
                var row = openingRows.FirstOrDefault(entry => string.Equals(entry.Code.Trim(), code, StringComparison.OrdinalIgnoreCase));
                var codeMoves = moves.GetValueOrDefault(code) ?? [];
                return new StockCodeBalance(code, item?.Name ?? row?.Name ?? "", item?.Unit ?? row?.Unit ?? "", start,
                    codeMoves.Where(move => move.Order == 0).Sum(move => move.Delta), -codeMoves.Where(move => move.Order == 1).Sum(move => move.Delta),
                    lowest, lowestOn);
            }).ToArray();
    }

    /// <summary>
    /// Purchase lines as the reference data holds them (code, and MISA's unit when it converted the line), the goods invoices of
    /// its period it does not hold (not entered there as stock purchases) and the lines it could not pair.
    /// </summary>
    public static ReferencePurchasePlan ReferencePurchases(ItemCatalogStore catalog, IEnumerable<InvoiceDocument> purchases,
        IReadOnlyList<ReferenceVoucher> reference)
    {
        var codes = new ReferenceCodes(reference, purchase: true);
        var byCode = catalog.Snapshot().GroupBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var lines = new List<StockLineAssignment>();
        var missing = new List<InvoiceDocument>();
        var unpaired = new List<string>();
        foreach (var invoice in purchases.OrderBy(invoice => DateOf(invoice) ?? DateOnly.MaxValue)
                     .ThenBy(invoice => NumberOrder(invoice.Identity.Number)).ThenBy(invoice => invoice.Identity.Number, StringComparer.Ordinal))
        {
            var held = codes.Match(invoice);
            if (held.Count == 0 && codes.Vouchers(invoice).Count == 0)
            {
                if (codes.Covers(DateOf(invoice))) missing.Add(invoice);
                continue;
            }
            var date = DateOf(invoice) ?? default;
            foreach (var line in invoice.Lines)
            {
                if (held.GetValueOrDefault(line.LineId) is not { } heldLine)
                {
                    if (line.Quantity > 0) unpaired.Add($"HĐ {invoice.Identity.Number}: {line.Name.Trim()} ({line.Unit.Trim()})");
                    continue;
                }
                var item = byCode.GetValueOrDefault(heldLine.Code) ?? new ItemCatalogEntry(heldLine.Code, heldLine.Name, heldLine.Unit);
                var matched = ByName(catalog, line);
                var entry = ReferenceEntry(line, heldLine);
                lines.Add(new(invoice.InvoiceId, line.LineId, invoice.Identity.Number, date, line.Name, line.Unit, line.Quantity!.Value,
                    line.UnitPrice, matched?.Code, item.Code, EnteredName(line, matched, item), entry.Unit, entry.Quantity, entry.UnitPrice,
                    entry.StockQuantity, StockAllocationKind.Reference));
            }
        }
        return new(lines, missing, unpaired);
    }

    // MISA shows the code's own name once it is chosen; the tool reads it back against the line's name.
    private static string EnteredName(InvoiceLine line, ItemCatalogEntry? matched, ItemCatalogEntry item)
        => item.Name.Trim().Length == 0 || matched is not null && string.Equals(matched.Code, item.Code, StringComparison.OrdinalIgnoreCase)
            || ItemCatalogStore.SameItemName(line.Name, item.Name) ? line.Name : item.Name;

    private static ItemCatalogEntry? ByName(ItemCatalogStore catalog, InvoiceLine line)
    {
        try { return catalog.Find(line.Name, line.Unit, allowKgToTon: true); }
        catch (AutomationException) { return null; }
    }

    /// <summary>Date the voucher is posted in MISA, which is what its stock follows.</summary>
    public static DateOnly? DateOf(InvoiceDocument invoice) => invoice.PostedDate ?? invoice.VoucherDate ?? invoice.Issued;

    private static long NumberOrder(string number)
        => long.TryParse(number.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : long.MaxValue;

    private static string List(IEnumerable<string> values, int take = 10)
    {
        var all = values.ToArray();
        return string.Join("; ", all.Take(take)) + (all.Length > take ? $"… (+{all.Length - take})" : "");
    }
}
