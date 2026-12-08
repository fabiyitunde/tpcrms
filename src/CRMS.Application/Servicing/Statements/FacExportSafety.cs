namespace CRMS.Application.Servicing.Statements;

/// <summary>
/// The rules every FAC document export follows (CRMS-LR-016 §10, EXPORT): identifiers masked to their last four
/// characters, and no spreadsheet cell that a spreadsheet program could read as a formula.
/// </summary>
public static class FacExportSafety
{
    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\t', '\r'];

    /// <summary>
    /// Text for a spreadsheet cell. Text that starts with =, +, -, @, a tab or a carriage return is prefixed with an
    /// apostrophe so no spreadsheet program treats it as a formula (OWASP CSV/formula injection). Numbers are written as
    /// numbers, never through here.
    /// </summary>
    public static string ExcelText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return Array.IndexOf(FormulaStarts, value[0]) >= 0 ? "'" + value : value;
    }

    /// <summary>Whether text would have been read as a formula without the guard.</summary>
    public static bool LooksLikeFormula(string? value) => !string.IsNullOrEmpty(value) && Array.IndexOf(FormulaStarts, value[0]) >= 0;

    /// <summary>An identifier with all but its last four characters starred.</summary>
    public static string? Mask(string? identifier) => Domain.Aggregates.Servicing.CreditFacility.Mask(identifier);

    /// <summary>A file name made only of safe characters.</summary>
    public static string FileName(string reference, string extension)
    {
        var safe = new string(reference.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        return $"{(safe.Length == 0 ? "document" : safe)}.{extension}";
    }
}
