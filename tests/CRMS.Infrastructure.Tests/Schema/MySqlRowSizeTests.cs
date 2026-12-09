using System.Text.RegularExpressions;
using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;
using Xunit.Abstractions;

namespace CRMS.Infrastructure.Tests.Schema;

/// <summary>
/// MySQL refuses any table whose declared columns could add up to more than 65,535 bytes in one row
/// (error 1118, "Row size too large"). Under utf8mb4 a varchar(n) counts as 4n bytes plus its length
/// prefix, so a handful of long varchar columns on one table is enough to cross it. MySQL DDL is not
/// transactional, so a migration that trips this half-applies and the next startup cannot migrate.
/// This works the worst-case row size of every table out of the EF model, the same model the
/// migrations are generated from, so a column that would cross the limit fails here first.
/// TEXT/BLOB columns are stored off-row and count only their pointer.
/// </summary>
public class MySqlRowSizeTests
{
    public const int MySqlMaxRowBytes = 65_535;

    private readonly ITestOutputHelper _output;
    public MySqlRowSizeTests(ITestOutputHelper output) => _output = output;

    private static CRMSDbContext NowhereContext()
    {
        var options = new DbContextOptionsBuilder<CRMSDbContext>()
            .UseMySql("Server=127.0.0.1;Port=1;Database=none;User=none;Password=none;Connection Timeout=2;",
                new MySqlServerVersion(new Version(8, 0, 36)))
            .Options;
        return new CRMSDbContext(options);
    }

    public static IReadOnlyList<(string Table, int Bytes)> RowSizes()
    {
        using var context = NowhereContext();
        var model = context.GetService<IDesignTimeModel>().Model;
        return model.GetRelationalModel().Tables
            .Select(t => (t.Name, Bytes: RowBytes(t)))
            .OrderByDescending(x => x.Bytes)
            .ToList();
    }

    public static int RowBytes(ITable table)
    {
        var bytes = 0;
        var nullable = 0;
        foreach (var column in table.Columns)
        {
            if (column.IsNullable) nullable++;
            bytes += ColumnBytes(column.StoreType, IsSingleByteCharset(column));
        }
        return bytes + (nullable + 7) / 8;
    }

    private static bool IsSingleByteCharset(IColumn column)
    {
        foreach (var annotation in column.GetAnnotations())
        {
            if ((annotation.Name.EndsWith("Collation", StringComparison.OrdinalIgnoreCase)
                 || annotation.Name.EndsWith("CharSet", StringComparison.OrdinalIgnoreCase))
                && annotation.Value is string value
                && (value.StartsWith("ascii", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("latin1", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        var collation = column.Collation;
        return collation != null && collation.StartsWith("ascii", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Worst-case bytes a column contributes to MySQL's 65,535-byte row limit.</summary>
    public static int ColumnBytes(string storeType, bool singleByteCharset = false)
    {
        var type = storeType.Trim().ToLowerInvariant();
        var perChar = singleByteCharset ? 1 : 4;

        var m = Regex.Match(type, @"^(var)?char\((\d+)\)");
        if (m.Success)
        {
            var n = int.Parse(m.Groups[2].Value) * perChar;
            return m.Groups[1].Success ? n + (n > 255 ? 2 : 1) : n;
        }
        m = Regex.Match(type, @"^(var)?binary\((\d+)\)");
        if (m.Success)
        {
            var n = int.Parse(m.Groups[2].Value);
            return m.Groups[1].Success ? n + (n > 255 ? 2 : 1) : n;
        }
        m = Regex.Match(type, @"^decimal\((\d+)(,\s*(\d+))?\)");
        if (m.Success)
        {
            var precision = int.Parse(m.Groups[1].Value);
            return precision / 2 + 1;
        }
        if (type.Contains("text") || type.Contains("blob") || type == "json") return 12;
        if (type.StartsWith("tinyint")) return 1;
        if (type.StartsWith("smallint")) return 2;
        if (type.StartsWith("mediumint")) return 3;
        if (type.StartsWith("bigint")) return 8;
        if (type.StartsWith("int")) return 4;
        if (type.StartsWith("bit")) return 8;
        if (type.StartsWith("double")) return 8;
        if (type.StartsWith("float")) return 4;
        if (type.StartsWith("datetime") || type.StartsWith("timestamp")) return 8;
        if (type.StartsWith("date")) return 3;
        if (type.StartsWith("time")) return 6;
        if (type.StartsWith("year")) return 1;
        if (type.StartsWith("enum") || type.StartsWith("set")) return 8;
        throw new InvalidOperationException($"Unknown store type '{storeType}': teach {nameof(ColumnBytes)} its size.");
    }

    [Fact]
    public void Every_table_fits_within_the_MySql_row_size_limit()
    {
        var sizes = RowSizes();
        foreach (var (table, size) in sizes)
            _output.WriteLine($"{table}: {size} bytes");

        var tooLarge = sizes.Where(x => x.Bytes > MySqlMaxRowBytes).ToList();
        Assert.True(tooLarge.Count == 0,
            "These tables exceed MySQL's 65,535-byte row limit (error 1118); move long varchar columns to longtext: "
            + string.Join(", ", tooLarge.Select(x => $"{x.Table}={x.Bytes}")));
    }

    [Theory]
    [InlineData("varchar(100)", false, 402)]
    [InlineData("varchar(36)", true, 37)]
    [InlineData("char(36)", true, 36)]
    [InlineData("longtext", false, 12)]
    [InlineData("decimal(18,2)", false, 10)]
    [InlineData("datetime(6)", false, 8)]
    public void Column_sizes_follow_the_MySql_rules(string storeType, bool ascii, int expected)
        => Assert.Equal(expected, ColumnBytes(storeType, ascii));

    [Fact]
    public void The_loan_repayment_tables_report_their_row_sizes()
    {
        // Prints the tables the loan repayment waves added or widened, for the release notes.
        var names = new[] { "FinancialSwitches", "FinancialSwitchChanges" };
        var sizes = RowSizes().ToDictionary(x => x.Table, x => x.Bytes);
        foreach (var name in names)
        {
            Assert.True(sizes.ContainsKey(name), name);
            _output.WriteLine($"{name}: {sizes[name]} bytes");
            Assert.True(sizes[name] <= MySqlMaxRowBytes, $"{name}: {sizes[name]}");
        }
    }
}
