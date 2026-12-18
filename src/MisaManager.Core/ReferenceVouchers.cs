using System.Text;
using System.Text.Json;

namespace MisaManager.Core;

/// <summary>One goods line of a voucher in a finished MISA data file: the code, unit and quantity MISA holds for it.</summary>
/// <param name="StockQuantity">Quantity in the code's main unit (MISA's MainQuantity, e.g. 0,25 Tấn for 250 kg).</param>
public sealed record ReferenceLine(string Code, string Name, string Unit, decimal Quantity, decimal UnitPrice, decimal Amount,
    decimal StockQuantity);

/// <summary>A sales or purchase voucher of a finished MISA data file ("Xuất khẩu dữ liệu").</summary>
/// <param name="Voucher">MISA's voucher number (BH…, PT…, NK…), only for messages.</param>
/// <param name="TaxCode">Seller MST of a purchase voucher; empty for sales.</param>
/// <param name="Number">Invoice number as entered in MISA; "760+1425" when one voucher was entered for several invoices.</param>
public sealed record ReferenceVoucher(bool Purchase, string Voucher, string TaxCode, string Series, string Number, DateOnly Date,
    IReadOnlyList<ReferenceLine> Lines)
{
    public IReadOnlyList<string> Numbers => [.. Number.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(ReferenceCodes.NumberKey).Where(number => number.Length > 0)];
}

public sealed record ReferenceVoucherFile(int SchemaVersion, DateTimeOffset UpdatedAt, string? Source, IReadOnlyList<ReferenceVoucher> Vouchers);

/// <summary>
/// The vouchers of a finished MISA data file of the company (<c>reference-vouchers.json</c>). While it holds data, sales and
/// purchase imports take every line's code from the same invoice there instead of choosing one, so a run from the first invoice
/// to the last enters the same codes as that file.
/// </summary>
public sealed class ReferenceVoucherStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private readonly object gate = new();
    private IReadOnlyList<ReferenceVoucher> vouchers = [];

    public ReferenceVoucherStore(string path)
    {
        FilePath = Path.GetFullPath(path);
        if (!File.Exists(FilePath)) return;
        var file = JsonSerializer.Deserialize<ReferenceVoucherFile>(File.ReadAllText(FilePath, Encoding.UTF8), Json)
            ?? throw new InvalidDataException("Dữ liệu MISA mẫu bị hỏng: " + FilePath);
        Source = file.Source;
        vouchers = file.Vouchers ?? [];
    }

    public string FilePath { get; }
    public string? Source { get; private set; }
    public int Count { get { lock (gate) return vouchers.Count; } }
    public event EventHandler? Changed;

    public IReadOnlyList<ReferenceVoucher> Snapshot() { lock (gate) return vouchers; }

    /// <summary>A data file is the whole company, so it replaces the previous one.</summary>
    public void Replace(IReadOnlyList<ReferenceVoucher> next, string sourceFile) => Update(next, sourceFile);

    public void Clear() => Update([], null);

    private void Update(IReadOnlyList<ReferenceVoucher> next, string? source)
    {
        lock (gate)
        {
            var (oldVouchers, oldSource) = (vouchers, Source);
            (vouchers, Source) = (next, source);
            try { SaveLocked(); }
            catch
            {
                (vouchers, Source) = (oldVouchers, oldSource);
                throw;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SaveLocked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, new ReferenceVoucherFile(1, DateTimeOffset.UtcNow, Source, vouchers), Json);
                stream.Flush(flushToDisk: true);
            }
            StateFiles.Commit(temporary, FilePath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

/// <summary>
/// Pairs the lines of an invoice with the lines MISA holds for the same invoice in the reference data (sales: series and
/// number; purchases: seller MST and number). Lines pair by position when they agree, otherwise with the first unused line of
/// the same quantity. One instance serves one pass over a list: a reference line is used once, so a voucher entered for
/// "1550+1889" gives its lines to the first of those invoices only.
/// </summary>
public sealed class ReferenceCodes
{
    private readonly Dictionary<string, List<ReferenceVoucher>> byNumber = new(StringComparer.Ordinal);
    private readonly HashSet<(ReferenceVoucher Voucher, int Line)> used = [];

    public ReferenceCodes(IEnumerable<ReferenceVoucher> vouchers, bool purchase)
    {
        var own = vouchers.Where(voucher => voucher.Purchase == purchase).ToArray();
        foreach (var voucher in own)
            foreach (var number in voucher.Numbers)
            {
                if (!byNumber.TryGetValue(number, out var list)) byNumber[number] = list = [];
                list.Add(voucher);
            }
        Count = own.Length;
        if (own.Length > 0) (From, To) = (own.Min(voucher => voucher.Date), own.Max(voucher => voucher.Date));
    }

    public int Count { get; }
    /// <summary>First and last voucher date: an invoice of this period missing from the data was not entered there.</summary>
    public DateOnly? From { get; }
    public DateOnly? To { get; }

    public bool Covers(DateOnly? date) => date is { } day && From <= day && day <= To;

    /// <summary>Vouchers entered for this invoice.</summary>
    public IReadOnlyList<ReferenceVoucher> Vouchers(InvoiceDocument invoice)
    {
        if (!byNumber.TryGetValue(NumberKey(invoice.Identity.Number), out var candidates)) return [];
        var series = invoice.Identity.Series.Trim();
        return [.. candidates.Where(voucher => (series.Length == 0 || voucher.Series.Trim().Length == 0
                || string.Equals(series, voucher.Series.Trim(), StringComparison.OrdinalIgnoreCase))
            && (!voucher.Purchase || SameSeller(invoice.Seller.TaxCode, voucher.TaxCode)))];
    }

    /// <summary>Reference line of each paired invoice line, by line id; marks them used.</summary>
    public IReadOnlyDictionary<string, ReferenceLine> Match(InvoiceDocument invoice)
    {
        var vouchers = Vouchers(invoice);
        var result = new Dictionary<string, ReferenceLine>(StringComparer.Ordinal);
        if (vouchers.Count == 0) return result;
        var slots = vouchers.SelectMany(voucher => voucher.Lines.Select((line, index) => new Slot(voucher, index, line))).ToArray();
        for (var position = 0; position < invoice.Lines.Length; position++)
        {
            var line = invoice.Lines[position];
            if (line.Quantity is not > 0) continue;
            var same = position < vouchers[0].Lines.Count ? new Slot(vouchers[0], position, vouchers[0].Lines[position]) : null;
            var pick = same is not null && !used.Contains((same.Voucher, same.Index))
                && (SameQuantity(line, same.Line) || SameAmount(line, same.Line))
                ? same
                : slots.FirstOrDefault(slot => !used.Contains((slot.Voucher, slot.Index)) && SameQuantity(line, slot.Line));
            if (pick is null) continue;
            used.Add((pick.Voucher, pick.Index));
            result[line.LineId] = pick.Line;
        }
        return result;
    }

    private sealed record Slot(ReferenceVoucher Voucher, int Index, ReferenceLine Line);

    /// <summary>"00760" and "760" are the same invoice number.</summary>
    public static string NumberKey(string? number)
    {
        var text = (number ?? "").Trim();
        var trimmed = text.TrimStart('0');
        return trimmed.Length == 0 && text.Length > 0 ? "0" : trimmed;
    }

    // Branch MSTs (0300408946-013) are told apart when both sides carry the branch; otherwise the first 10 digits decide.
    private static bool SameSeller(string? invoiceTax, string? referenceTax)
    {
        var (left, right) = (PartyCatalogStore.TaxKey(invoiceTax), PartyCatalogStore.TaxKey(referenceTax));
        if (left.Length == 0 || right.Length == 0 || left == right) return true;
        return left.Length >= 10 && right.Length >= 10 && left[..10] == right[..10] && (left.Length == 10 || right.Length == 10);
    }

    // The same goods quantity: equal in the same unit, or the same weight (250 kg = 0,25 Tấn).
    private static bool SameQuantity(InvoiceLine line, ReferenceLine reference)
    {
        if (line.Quantity is not { } quantity || reference.Quantity <= 0) return false;
        if (ItemCatalogStore.NameKey(line.Unit) == ItemCatalogStore.NameKey(reference.Unit)) return quantity == reference.Quantity;
        return StockUnits.KilogramsPer(line.Unit, line.Name) is { } from && StockUnits.KilogramsPer(reference.Unit, reference.Name) is { } to
            && quantity * from == reference.Quantity * to;
    }

    private static bool SameAmount(InvoiceLine line, ReferenceLine reference)
        => reference.Quantity > 0 && line.AmountBeforeTax is { } amount && Math.Abs(amount - reference.Amount) <= 1;
}
