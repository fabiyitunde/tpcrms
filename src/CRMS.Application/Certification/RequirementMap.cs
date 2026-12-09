using System.Text.RegularExpressions;

namespace CRMS.Application.Certification;

/// <summary>One requirement a test proves: the issue that owns it ("LR-013") and its ID ("CBS-006").</summary>
public sealed record RequirementRef(string Issue, string Id);

/// <summary>
/// Which requirements a test proves, read from two places (CRMS-LR-020 EVREG):
/// <list type="number">
/// <item>the traceability register (docs/loan-repayment/traceability.md): every row's Test column names the tests that
/// prove it, as <c>Class.Method</c>, <c>Class.Prefix_*</c>, or further methods of the same class after a comma;</item>
/// <item>the test's own name, where it is named after IDs: <c>UAT_033_...</c> proves UAT-033, <c>GATE_G8_...</c> GATE-G8,
/// <c>RC_001_and_RC_007_...</c> RC-001 and RC-007. An ID found this way takes its issue from the register when exactly one
/// issue has that ID; otherwise from the class's own register rows (also for an ID the register does not list, when the class
/// proves rows of one issue only); otherwise LR-020 for the release IDs; else blank.</item>
/// </list>
/// </summary>
public sealed class RequirementMap
{
    private sealed record TestPattern(string Class, string Method, bool Prefix, RequirementRef Requirement);

    private readonly List<TestPattern> _patterns = [];
    private readonly Dictionary<string, HashSet<string>> _issuesById = new(StringComparer.OrdinalIgnoreCase);

    public int RowCount { get; private set; }

    private static readonly Regex Section = new(@"^##\s+(LR-\d{3})\b", RegexOptions.Compiled);
    private static readonly Regex QualifiedName = new(@"^([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z_][A-Za-z0-9_]*\*?)", RegexOptions.Compiled);
    private static readonly Regex BareName = new(@"^([A-Za-z_][A-Za-z0-9_]*_[A-Za-z0-9_]*\*?)$", RegexOptions.Compiled);

    /// <summary>The IDs of CRMS-LR-020 (#24): a release ID found in a test name belongs here.</summary>
    private static readonly string[] ReleasePrefixes = ["UAT", "GATE", "TS", "E2E", "SW", "DLV", "PHASES", "EVREG", "MIGCTL", "L20"];

    public static RequirementMap Empty => new();

    /// <summary>Reads the register's tables.</summary>
    public static RequirementMap FromRegister(string? markdown)
    {
        var map = new RequirementMap();
        if (string.IsNullOrWhiteSpace(markdown)) return map;
        string? issue = null;
        var testColumn = -1;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var section = Section.Match(line);
            if (section.Success)
            {
                issue = section.Groups[1].Value;
                testColumn = -1;
                continue;
            }
            if (line.StartsWith("## ", StringComparison.Ordinal)) { issue = null; continue; }
            if (issue is null || !line.StartsWith('|')) continue;
            var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (cells.Length > 0 && cells[0] == "ID")
            {
                testColumn = Array.FindIndex(cells, c => c == "Test");
                continue;
            }
            if (cells.Length == 0 || cells[0].StartsWith("---", StringComparison.Ordinal) || cells[0].Length == 0) continue;
            var id = cells[0].Trim('`').ToUpperInvariant();
            map.AddId(id, issue);
            map.RowCount++;
            if (testColumn > 0 && testColumn < cells.Length)
                map.AddTests(cells[testColumn], new RequirementRef(issue, id));
        }
        return map;
    }

    private void AddId(string id, string issue)
    {
        if (!_issuesById.TryGetValue(id, out var set)) _issuesById[id] = set = new HashSet<string>(StringComparer.Ordinal);
        set.Add(issue);
    }

    private void AddTests(string cell, RequirementRef req)
    {
        foreach (var part in cell.Replace("`", "").Split(';'))
        {
            string? cls = null;
            foreach (var token in part.Split(',').Select(t => t.Trim()))
            {
                var q = QualifiedName.Match(token);
                if (q.Success)
                {
                    cls = q.Groups[1].Value;
                    Add(cls, q.Groups[2].Value, req);
                    continue;
                }
                var first = token.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (cls is not null && BareName.IsMatch(first))
                    Add(cls, first, req);
            }
        }
    }

    private void Add(string cls, string method, RequirementRef req)
    {
        var prefix = method.EndsWith('*');
        _patterns.Add(new TestPattern(cls, prefix ? method.TrimEnd('*') : method, prefix, req));
    }

    /// <summary>The requirements a test proves. <paramref name="fullName"/> is the TRX's test name: Namespace.Class.Method,
    /// possibly with arguments in brackets.</summary>
    public IReadOnlyList<RequirementRef> For(string fullName)
    {
        var name = fullName;
        var paren = name.IndexOf('(');
        if (paren > 0) name = name[..paren];
        var lastDot = name.LastIndexOf('.');
        var method = lastDot >= 0 ? name[(lastDot + 1)..] : name;
        var before = lastDot >= 0 ? name[..lastDot] : "";
        var cls = before.Contains('.') ? before[(before.LastIndexOf('.') + 1)..] : before;
        // A nested class in a TRX name reads Outer+Inner.
        if (cls.Contains('+')) cls = cls[(cls.LastIndexOf('+') + 1)..];

        var found = new List<RequirementRef>();
        foreach (var p in _patterns)
            if (string.Equals(p.Class, cls, StringComparison.Ordinal)
                && (p.Prefix ? method.StartsWith(p.Method, StringComparison.Ordinal) : string.Equals(p.Method, method, StringComparison.Ordinal)))
                found.Add(p.Requirement);

        var classIssues = _patterns.Where(p => p.Class == cls).Select(p => p.Requirement.Issue).Distinct().ToList();
        foreach (var id in IdsInName(method))
        {
            if (found.Any(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase))) continue;
            string issue;
            if (_issuesById.TryGetValue(id, out var owners) && owners.Count == 1) issue = owners.First();
            else if (owners is not null && classIssues.Intersect(owners).Count() == 1) issue = classIssues.Intersect(owners).First();
            else if (owners is null && classIssues.Count == 1) issue = classIssues[0];
            else if (ReleasePrefixes.Any(r => id.StartsWith(r + "-", StringComparison.Ordinal) || id == r)) issue = "LR-020";
            else issue = "";
            found.Add(new RequirementRef(issue, id));
        }
        return found.Distinct().ToList();
    }

    /// <summary>
    /// The IDs a method name is named after: an upper-case word (with an optional upper-case second word) followed by a
    /// number or a letter-and-number token. UAT_033_x gives UAT-033; GATE_G8_x gives GATE-G8; SW_5_x gives SW-5.
    /// </summary>
    public static IReadOnlyList<string> IdsInName(string method)
    {
        var tokens = method.Split('_');
        var ids = new List<string>();
        for (var i = 0; i < tokens.Length - 1; i++)
        {
            if (!IsUpperWord(tokens[i])) continue;
            var j = i + 1;
            var head = tokens[i];
            if (IsUpperWord(tokens[j]) && j + 1 < tokens.Length && IsNumberToken(tokens[j + 1]))
            {
                head += "-" + tokens[j];
                j++;
            }
            if (IsNumberToken(tokens[j]))
            {
                ids.Add($"{head}-{tokens[j]}".ToUpperInvariant());
                i = j;
            }
        }
        return ids.Distinct().ToList();
    }

    private static bool IsUpperWord(string t) => t.Length is > 0 and <= 8 && t.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9') && char.IsLetter(t[0]);

    private static bool IsNumberToken(string t) =>
        t.Length is > 0 and <= 5 && (t.All(char.IsDigit) || (char.IsUpper(t[0]) && t.Length > 1 && t[1..].All(char.IsDigit)));
}
