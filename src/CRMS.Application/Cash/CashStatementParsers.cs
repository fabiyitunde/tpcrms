using System.Globalization;
using System.Text;
using CRMS.Domain.Aggregates.Cash;
using CRMS.Domain.Common;

namespace CRMS.Application.Cash;

/// <summary>What a statement file holds once read: the account it is for, its period and balances, and its lines.</summary>
public sealed record ParsedStatement(
    CashStatementFormat Format,
    string? AccountNumber,
    string? Currency,
    string? StatementNumber,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    decimal? OpeningBalance,
    decimal? ClosingBalance,
    IReadOnlyList<CashStatementLineData> Lines);

/// <summary>
/// Reads a bank statement (channel F, CRMS-LR-010 §3). Two formats: SWIFT MT940, and CSV with a header row. A file
/// that cannot be read in full is refused whole; nothing is imported from part of a file. Amounts are read as
/// decimals, never through floating point, and must be more than zero with at most two decimal places.
/// <para>
/// CSV columns, by header name (any order, case and spacing ignored): <c>ValueDate</c> and <c>Reference</c> are
/// required; the amount is either <c>Credit</c> and <c>Debit</c> columns, or <c>Amount</c> with <c>Direction</c>
/// (CR/DR, C/D), or a signed <c>Amount</c>. Optional: <c>PostingDate</c>, <c>Currency</c>, <c>Account</c> (must be the
/// collection account), <c>PayerAccount</c>, <c>PayerName</c>, <c>PayerBank</c>, <c>VirtualAccount</c>,
/// <c>PaymentReference</c>, <c>Narration</c>, <c>ReturnOf</c> (the reference of the credit a debit returns) and
/// <c>Channel</c> (TRANSFER, BRANCH, DEPOSIT). Dates as yyyy-MM-dd, dd/MM/yyyy or dd-MMM-yyyy.
/// </para>
/// <para>
/// MT940: <c>:25:</c> account, <c>:28C:</c> statement number, <c>:60F:</c>/<c>:62F:</c> balances, each <c>:61:</c> a
/// line (value date, optional entry date, C/D/RC/RD mark, amount, type code, the account owner's reference, then the
/// bank's reference after <c>//</c>), and the <c>:86:</c> after it the information to the account owner, whose
/// sub-fields are read when present: <c>/EREF/</c> or <c>/REF/</c> payment reference, <c>/ACCT/</c> or <c>/IBAN/</c>
/// payer account, <c>/ORDP/</c> or <c>/NAME/</c> payer name, <c>/VA/</c> virtual account, <c>/RTRN/</c> or
/// <c>/ORIG/</c> the credit a return undoes, <c>/REMI/</c> narration. RC (reversal of a credit) is read as a return.
/// </para>
/// </summary>
public static class CashStatementParsers
{
    public static CashStatementFormat Detect(string fileName, string text)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (ext is ".sta" or ".mt940" or ".940") return CashStatementFormat.Mt940;
        if (ext == ".csv") return CashStatementFormat.Csv;
        return text.Contains(":61:", StringComparison.Ordinal) && text.Contains(":25:", StringComparison.Ordinal)
            ? CashStatementFormat.Mt940
            : CashStatementFormat.Csv;
    }

    public static Result<ParsedStatement> Parse(string fileName, byte[] content)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.Latin1.GetString(content);
        }
        text = text.TrimStart('﻿');
        return Detect(fileName, text) == CashStatementFormat.Mt940 ? ParseMt940(text) : ParseCsv(text);
    }

    // ── CSV ──────────────────────────────────────────────────────────────────────────────────

    private static readonly Dictionary<string, string> CsvAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["valuedate"] = "ValueDate", ["value"] = "ValueDate", ["valuedt"] = "ValueDate",
        ["postingdate"] = "PostingDate", ["bookingdate"] = "PostingDate", ["transactiondate"] = "PostingDate", ["trandate"] = "PostingDate",
        ["reference"] = "Reference", ["transactionreference"] = "Reference", ["bankreference"] = "Reference", ["tranref"] = "Reference", ["ref"] = "Reference",
        ["credit"] = "Credit", ["creditamount"] = "Credit", ["debit"] = "Debit", ["debitamount"] = "Debit",
        ["amount"] = "Amount", ["direction"] = "Direction", ["drcr"] = "Direction", ["crdr"] = "Direction", ["type"] = "Direction",
        ["currency"] = "Currency", ["ccy"] = "Currency",
        ["account"] = "Account", ["accountnumber"] = "Account",
        ["payeraccount"] = "PayerAccount", ["originatoraccount"] = "PayerAccount", ["senderaccount"] = "PayerAccount",
        ["payername"] = "PayerName", ["originatorname"] = "PayerName", ["sendername"] = "PayerName",
        ["payerbank"] = "PayerBank", ["payerbankcode"] = "PayerBank", ["senderbank"] = "PayerBank",
        ["virtualaccount"] = "VirtualAccount", ["virtualaccountnumber"] = "VirtualAccount",
        ["paymentreference"] = "PaymentReference", ["customerreference"] = "PaymentReference",
        ["narration"] = "Narration", ["description"] = "Narration", ["remarks"] = "Narration",
        ["returnof"] = "ReturnOf", ["originalreference"] = "ReturnOf", ["reversalof"] = "ReturnOf",
        ["channel"] = "Channel",
    };

    public static Result<ParsedStatement> ParseCsv(string text)
    {
        var rows = ReadCsvRows(text);
        if (rows.Count == 0) return Result.Failure<ParsedStatement>("The file is empty.");
        var header = rows[0].Select(h => CsvAliases.TryGetValue(new string(h.Where(char.IsLetterOrDigit).ToArray()), out var n) ? n : null).ToList();
        int Col(string name) => header.IndexOf(name);
        if (Col("ValueDate") < 0 || Col("Reference") < 0)
            return Result.Failure<ParsedStatement>("The CSV needs a header row with at least ValueDate and Reference columns.");
        var hasSplit = Col("Credit") >= 0 || Col("Debit") >= 0;
        if (!hasSplit && Col("Amount") < 0)
            return Result.Failure<ParsedStatement>("The CSV needs Credit and Debit columns, or an Amount column.");

        var lines = new List<CashStatementLineData>();
        string? account = null, currency = null;
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            string? Get(string name) { var i = Col(name); return i >= 0 && i < row.Count && !string.IsNullOrWhiteSpace(row[i]) ? row[i].Trim() : null; }
            var lineNo = r + 1;

            if (!TryDate(Get("ValueDate"), out var valueDate))
                return Result.Failure<ParsedStatement>($"Row {lineNo}: the value date '{Get("ValueDate")}' is not a date.");
            DateOnly? postingDate = null;
            if (Get("PostingDate") is { } pd)
            {
                if (!TryDate(pd, out var p)) return Result.Failure<ParsedStatement>($"Row {lineNo}: the posting date '{pd}' is not a date.");
                postingDate = p;
            }
            var reference = Get("Reference");
            if (reference is null) return Result.Failure<ParsedStatement>($"Row {lineNo}: the bank's reference is missing.");
            if (reference.Length > 64) return Result.Failure<ParsedStatement>($"Row {lineNo}: the bank's reference is longer than 64 characters.");

            decimal amount;
            CashLineDirection direction;
            if (hasSplit)
            {
                var credit = Get("Credit");
                var debit = Get("Debit");
                if (credit is not null && debit is not null && TryAmount(credit, out var c1) && TryAmount(debit, out var d1) && c1 != 0 && d1 != 0)
                    return Result.Failure<ParsedStatement>($"Row {lineNo}: both a credit and a debit.");
                if (credit is not null && TryAmount(credit, out var c) && c != 0) { amount = c; direction = CashLineDirection.Credit; }
                else if (debit is not null && TryAmount(debit, out var d) && d != 0) { amount = d; direction = CashLineDirection.Debit; }
                else return Result.Failure<ParsedStatement>($"Row {lineNo}: no amount could be read.");
            }
            else
            {
                if (!TryAmount(Get("Amount"), out var a, allowSign: true))
                    return Result.Failure<ParsedStatement>($"Row {lineNo}: the amount '{Get("Amount")}' could not be read.");
                var dir = Get("Direction")?.ToUpperInvariant();
                direction = dir is "DR" or "D" or "DEBIT" ? CashLineDirection.Debit
                    : dir is "CR" or "C" or "CREDIT" ? CashLineDirection.Credit
                    : a < 0 ? CashLineDirection.Debit : CashLineDirection.Credit;
                amount = Math.Abs(a);
            }
            if (amount <= 0) return Result.Failure<ParsedStatement>($"Row {lineNo}: the amount must be more than zero.");
            if (decimal.Round(amount, 2) != amount) return Result.Failure<ParsedStatement>($"Row {lineNo}: the amount has more than two decimal places.");

            var rowAccount = Get("Account");
            if (rowAccount is not null)
            {
                if (account is not null && CashCollectionAccount.Norm(account) != CashCollectionAccount.Norm(rowAccount))
                    return Result.Failure<ParsedStatement>($"Row {lineNo}: the file holds more than one account.");
                account = rowAccount;
            }
            var rowCurrency = Get("Currency");
            if (rowCurrency is not null) currency ??= rowCurrency.ToUpperInvariant();

            lines.Add(new CashStatementLineData(reference, valueDate, postingDate, amount, direction, rowCurrency?.ToUpperInvariant() ?? "",
                Get("PayerAccount"), Get("PayerName"), Get("PayerBank"), Get("VirtualAccount"), Get("PaymentReference"), Get("Narration"),
                Get("ReturnOf"), ChannelOf(Get("Channel"), Get("VirtualAccount"))));
        }
        if (lines.Count == 0) return Result.Failure<ParsedStatement>("The file holds no statement lines.");
        return Result.Success(new ParsedStatement(CashStatementFormat.Csv, account, currency, null, lines.Min(l => l.ValueDate),
            lines.Max(l => l.ValueDate), null, null, lines));
    }

    private static CashLineChannel ChannelOf(string? channel, string? virtualAccount)
    {
        if (!string.IsNullOrWhiteSpace(virtualAccount)) return CashLineChannel.VirtualAccount;
        var c = channel?.ToUpperInvariant() ?? "";
        if (c.Contains("BRANCH") || c.Contains("DEPOSIT") || c.Contains("CASH") || c is "CSH" or "DEP") return CashLineChannel.BranchDeposit;
        if (c.Contains("TRANSFER") || c.Contains("TRF") || c.Contains("NIP") || c.Contains("RTGS")) return CashLineChannel.Transfer;
        return channel is null ? CashLineChannel.Transfer : CashLineChannel.Unknown;
    }

    private static List<List<string>> ReadCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"': quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                default: field.Append(ch); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    // ── MT940 ────────────────────────────────────────────────────────────────────────────────

    public static Result<ParsedStatement> ParseMt940(string text)
    {
        var fields = new List<(string Tag, string Value)>();
        string? tag = null;
        var value = new StringBuilder();
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var lineText = raw.TrimEnd();
            if (lineText.StartsWith(':') && lineText.IndexOf(':', 1) is var close and > 1 && close <= 5)
            {
                if (tag is not null) fields.Add((tag, value.ToString()));
                tag = lineText[1..close];
                value.Clear().Append(lineText[(close + 1)..]);
            }
            else if (tag is not null && lineText.Length > 0 && lineText != "-" && !lineText.StartsWith('{'))
                value.Append('\n').Append(lineText);
        }
        if (tag is not null) fields.Add((tag, value.ToString()));
        if (fields.Count == 0) return Result.Failure<ParsedStatement>("The file holds no MT940 fields.");

        string? account = null, statementNo = null, currency = null;
        DateOnly? from = null, to = null;
        decimal? opening = null, closing = null;
        var lines = new List<CashStatementLineData>();
        for (var i = 0; i < fields.Count; i++)
        {
            var (t, v) = fields[i];
            switch (t)
            {
                case "25":
                    var acct = v.Trim();
                    var slash = acct.LastIndexOf('/');
                    account = slash >= 0 ? acct[(slash + 1)..] : acct;
                    break;
                case "28C":
                    statementNo = v.Trim();
                    break;
                case "60F" or "60M":
                    var open = Balance(v);
                    if (open is null) return Result.Failure<ParsedStatement>($"The opening balance '{v}' could not be read.");
                    from ??= open.Value.Date;
                    currency ??= open.Value.Currency;
                    opening ??= open.Value.Amount;
                    break;
                case "62F" or "62M":
                    var close = Balance(v);
                    if (close is null) return Result.Failure<ParsedStatement>($"The closing balance '{v}' could not be read.");
                    to = close.Value.Date;
                    closing = close.Value.Amount;
                    break;
                case "61":
                    var info = i + 1 < fields.Count && fields[i + 1].Tag == "86" ? fields[i + 1].Value : null;
                    var parsed = Statement61(v, info, currency ?? "", lines.Count + 1);
                    if (parsed.IsFailure) return Result.Failure<ParsedStatement>(parsed.Error);
                    lines.Add(parsed.Value);
                    break;
            }
        }
        if (account is null) return Result.Failure<ParsedStatement>("The MT940 file names no account (:25:).");
        if (lines.Count == 0) return Result.Failure<ParsedStatement>("The MT940 file holds no statement lines (:61:).");
        return Result.Success(new ParsedStatement(CashStatementFormat.Mt940, account, currency, statementNo,
            from ?? lines.Min(l => l.ValueDate), to ?? lines.Max(l => l.ValueDate), opening, closing, lines));
    }

    private static (DateOnly Date, string Currency, decimal Amount)? Balance(string v)
    {
        v = v.Trim();
        if (v.Length < 11) return null;
        var sign = v[0] == 'D' ? -1 : 1;
        if (!TryYymmdd(v.Substring(1, 6), out var date)) return null;
        var currency = v.Substring(7, 3);
        if (!TryAmount(v[10..], out var amount)) return null;
        return (date, currency, sign * amount);
    }

    private static Result<CashStatementLineData> Statement61(string v, string? info, string currency, int n)
    {
        var first = v.Split('\n')[0].Trim();
        var pos = 0;
        if (first.Length < 6 || !TryYymmdd(first[..6], out var valueDate))
            return Result.Failure<CashStatementLineData>($"Statement line {n}: the value date in ':61:{first}' could not be read.");
        pos = 6;
        DateOnly? entry = null;
        if (first.Length >= pos + 4 && first.Substring(pos, 4).All(char.IsDigit))
        {
            if (int.TryParse(first.Substring(pos, 2), out var mm) && int.TryParse(first.Substring(pos + 2, 2), out var dd)
                && mm is >= 1 and <= 12 && dd >= 1 && dd <= DateTime.DaysInMonth(valueDate.Year, mm))
            {
                var e = new DateOnly(valueDate.Year, mm, dd);
                // An entry date in January for a December value date is the next year.
                if (e < valueDate.AddMonths(-6)) e = e.AddYears(1);
                entry = e;
            }
            pos += 4;
        }
        string mark;
        if (first.Length >= pos + 2 && first.Substring(pos, 2) is "RC" or "RD") { mark = first.Substring(pos, 2); pos += 2; }
        else if (first.Length > pos && first[pos] is 'C' or 'D') { mark = first[pos].ToString(); pos += 1; }
        else return Result.Failure<CashStatementLineData>($"Statement line {n}: no debit or credit mark in ':61:{first}'.");
        // An optional funds code (third letter of the currency).
        if (first.Length > pos && char.IsLetter(first[pos])) pos++;
        var amountStart = pos;
        while (first.Length > pos && (char.IsDigit(first[pos]) || first[pos] == ',')) pos++;
        if (!TryAmount(first[amountStart..pos], out var amount) || amount <= 0)
            return Result.Failure<CashStatementLineData>($"Statement line {n}: the amount in ':61:{first}' could not be read.");
        if (decimal.Round(amount, 2) != amount)
            return Result.Failure<CashStatementLineData>($"Statement line {n}: the amount has more than two decimal places.");
        var typeCode = first.Length >= pos + 4 ? first.Substring(pos + 1, 3).ToUpperInvariant() : "";
        pos = Math.Min(first.Length, pos + 4);
        var refs = first[pos..];
        var split = refs.IndexOf("//", StringComparison.Ordinal);
        var customerRef = (split >= 0 ? refs[..split] : refs).Trim();
        var bankRef = split >= 0 ? refs[(split + 2)..].Trim() : null;
        if (string.Equals(customerRef, "NONREF", StringComparison.OrdinalIgnoreCase)) customerRef = "";
        var lineRef = !string.IsNullOrWhiteSpace(bankRef) ? bankRef : customerRef;
        if (string.IsNullOrWhiteSpace(lineRef))
            return Result.Failure<CashStatementLineData>($"Statement line {n}: the line carries neither the bank's reference nor the account owner's.");

        var sub = SubFields(info);
        var direction = mark is "C" or "RD" ? CashLineDirection.Credit : CashLineDirection.Debit;
        var returnOf = sub.GetValueOrDefault("RTRN") ?? sub.GetValueOrDefault("ORIG");
        if (mark == "RC" && returnOf is null && customerRef.Length > 0) returnOf = customerRef;
        var paymentRef = sub.GetValueOrDefault("EREF") ?? sub.GetValueOrDefault("REF") ?? (customerRef.Length > 0 && mark is "C" ? customerRef : null);
        var va = sub.GetValueOrDefault("VA") ?? sub.GetValueOrDefault("VACC");
        var channel = va is not null ? CashLineChannel.VirtualAccount
            : typeCode is "CSH" or "DEP" or "CHK" ? CashLineChannel.BranchDeposit
            : typeCode is "TRF" or "NIP" or "RTI" ? CashLineChannel.Transfer
            : CashLineChannel.Unknown;
        var narration = sub.GetValueOrDefault("REMI") ?? (sub.Count == 0 ? info?.Replace('\n', ' ').Trim() : null);
        return Result.Success(new CashStatementLineData(lineRef, valueDate, entry, amount, direction, currency,
            sub.GetValueOrDefault("ACCT") ?? sub.GetValueOrDefault("IBAN") ?? sub.GetValueOrDefault("ACC"),
            sub.GetValueOrDefault("ORDP") ?? sub.GetValueOrDefault("NAME"), sub.GetValueOrDefault("BANK"), va, paymentRef, narration,
            returnOf, channel));
    }

    /// <summary>"/KEY/value/KEY2/value2" sub-fields of an :86: line.</summary>
    private static Dictionary<string, string> SubFields(string? info)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(info)) return result;
        var flat = info.Replace("\n", "").Trim();
        if (!flat.StartsWith('/')) return result;
        var parts = flat.Split('/');
        // parts[0] is empty; then key, value, key, value...
        for (var i = 1; i + 1 < parts.Length; i += 2)
        {
            var key = parts[i].Trim();
            var val = parts[i + 1].Trim();
            if (key.Length is > 0 and <= 5 && key.All(char.IsLetter) && val.Length > 0 && !result.ContainsKey(key))
                result[key] = val;
        }
        return result;
    }

    // ── Values ───────────────────────────────────────────────────────────────────────────────

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MMM-yyyy", "d-MMM-yyyy", "dd MMM yyyy", "yyyyMMdd"];

    private static bool TryDate(string? s, out DateOnly date) =>
        DateOnly.TryParseExact(s?.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool TryYymmdd(string s, out DateOnly date)
    {
        date = default;
        if (s.Length != 6 || !s.All(char.IsDigit)) return false;
        var yy = int.Parse(s[..2], CultureInfo.InvariantCulture);
        var mm = int.Parse(s.Substring(2, 2), CultureInfo.InvariantCulture);
        var dd = int.Parse(s.Substring(4, 2), CultureInfo.InvariantCulture);
        if (mm is < 1 or > 12) return false;
        var year = 2000 + yy;
        if (dd < 1 || dd > DateTime.DaysInMonth(year, mm)) return false;
        date = new DateOnly(year, mm, dd);
        return true;
    }

    /// <summary>A decimal amount: "1,234.50" in CSV, "1234,50" in MT940 (a single comma with up to two digits after it).</summary>
    private static bool TryAmount(string? s, out decimal amount, bool allowSign = false)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim().Replace(" ", "").Replace("₦", "").Replace("NGN", "", StringComparison.OrdinalIgnoreCase);
        var negative = false;
        if (t.StartsWith('(') && t.EndsWith(')')) { negative = true; t = t[1..^1]; }
        if (t.StartsWith('-')) { negative = true; t = t[1..]; }
        if (negative && !allowSign) return false;
        var lastComma = t.LastIndexOf(',');
        if (!t.Contains('.') && lastComma >= 0 && t.Length - lastComma - 1 <= 2 && t.Count(c => c == ',') == 1)
            t = t.Replace(',', '.');
        else
            t = t.Replace(",", "");
        if (t.EndsWith('.')) t += "0";
        if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v)) return false;
        amount = negative ? -v : v;
        return true;
    }
}
