using CxPreflight.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace CxPreflight.Core.Tests;

/// <summary>
/// Parity with the pyRevit FlightDeck, on real models.
///
/// tests/fixtures/parity/&lt;model&gt;.pyrevit.json is written in Revit by the pyRevit dump
/// (tools/parity, button "Dump Params Audit"): what pyRevit read from the model and what its
/// audit said. &lt;model&gt;.preflight.json is the same thing written by the add-in (Shift + Run Checks).
///
///   1. Logic parity: the C# audit, fed pyRevit's inputs, must give pyRevit's result row for row.
///   2. Reader parity: the add-in must read the same inputs from the model as pyRevit.
/// </summary>
public class ParityTests
{
    private readonly ITestOutputHelper _out;

    public ParityTests(ITestOutputHelper output) => _out = output;

    private static string FixtureDir => Path.Combine(AppContext.BaseDirectory, "fixtures", "parity");

    private static IEnumerable<string> Fixtures(string producer) =>
        Directory.Exists(FixtureDir) ? Directory.GetFiles(FixtureDir, "*." + producer + ".json").OrderBy(f => f) : Enumerable.Empty<string>();

    private static ParityFixture Load(string path) => ParityFixture.FromJson(File.ReadAllText(path));

    [Fact]
    public void Csharp_audit_matches_pyrevit_on_pyrevit_inputs()
    {
        Ruleset rules = ParameterAuditTests.RealRules();
        int n = 0;
        foreach (string path in Fixtures("pyrevit"))
        {
            n++;
            ParityFixture f = Load(path);
            string name = Path.GetFileName(path);
            Assert.True(f.MappingSha256 == rules.MappingSha256 && f.ChecklistSha256 == rules.ChecklistSha256,
                $"{name} was dumped with different rules files than data/rules. Copy the same files into data/rules, or dump again.");
            Assert.NotNull(f.Audit);

            var req = new Requirements(rules.Mapping, rules.Checklist, ProjectSetup.FromLog(f.Log));
            ParameterAuditResult mine = ParameterAudit.Run(req, f.Bindings, new CategoryNames(f.CategoryNames), f.ExpandedIndex());

            _out.WriteLine($"{name}: pyRevit {f.Audit!.Headline}");
            _out.WriteLine($"{name}: C#      {mine.Headline}");
            Assert.Equal((f.Audit.Total, f.Audit.Missing, f.Audit.Partial), (mine.Total, mine.Missing, mine.Partial));
            Assert.Equal(f.Audit.Rows.Select(Row), mine.Rows.Select(Row));
        }
        if (n == 0) _out.WriteLine("No pyRevit parity fixtures yet in tests/fixtures/parity. See tools/parity/README.md.");
    }

    [Fact]
    public void Addin_reads_the_same_inputs_as_pyrevit()
    {
        foreach (string path in Fixtures("preflight"))
        {
            string twin = path.Replace(".preflight.json", ".pyrevit.json");
            if (!File.Exists(twin)) { _out.WriteLine($"{Path.GetFileName(path)}: no pyRevit twin, skipped."); continue; }
            ParityFixture cs = Load(path), py = Load(twin);

            Assert.Equal(py.MappingSha256, cs.MappingSha256);
            Assert.Equal(Sorted(py.CategoryNames.Select(kv => kv.Key + "=" + kv.Value)), Sorted(cs.CategoryNames.Select(kv => kv.Key + "=" + kv.Value)));
            // pyRevit keys bindings by name, so of two parameters with the same name only the last is kept;
            // the add-in lists both, and its audit keeps the last one too.
            var csLast = cs.Bindings.GroupBy(b => b.Name).Select(g => g.Last());
            Assert.Equal(Sorted(py.Bindings.Select(Binding)), Sorted(csLast.Select(Binding)));
            foreach (var dup in cs.Bindings.GroupBy(b => b.Name).Where(g => g.Count() > 1))
                _out.WriteLine($"{Path.GetFileName(path)}: {dup.Count()} project parameters are named \"{dup.Key}\".");
            Assert.Equal(Sorted(py.Index.Select(Group)), Sorted(cs.Index.Select(Group)));
            Assert.Equal(py.Audit!.Rows.Select(Row), cs.Audit!.Rows.Select(Row));
            _out.WriteLine($"{Path.GetFileName(path)}: same inputs, {cs.ElementCount:N0} elements; pyRevit {py.DurationSeconds:0.0} s, add-in {cs.DurationSeconds:0.0} s.");
        }
    }

    /// <summary>
    /// BLK3 against today's pyRevit run. The handover quotes 320 of 338 missing from the October
    /// run, before the 17 Nov checklist; the rules have changed since, so pyRevit's current
    /// result on the same rules files is the target, and the October figure is only reported.
    /// </summary>
    [Fact]
    public void Blk3_matches_pyrevit_today()
    {
        string? path = Fixtures("pyrevit").FirstOrDefault(p => Path.GetFileName(p).Contains("BLK3", StringComparison.OrdinalIgnoreCase));
        if (path == null) { _out.WriteLine("No BLK3 pyRevit fixture yet."); return; }
        ParityFixture f = Load(path);
        Ruleset rules = ParameterAuditTests.RealRules();
        var req = new Requirements(rules.Mapping, rules.Checklist, ProjectSetup.FromLog(f.Log));
        var mine = ParameterAudit.Run(req, f.Bindings, new CategoryNames(f.CategoryNames), f.ExpandedIndex());
        _out.WriteLine($"C#: {mine.Headline}  (handover, October: 320 of 338 missing)");
        Assert.Equal((f.Audit!.Total, f.Audit.Missing), (mine.Total, mine.Missing));
    }

    /// <summary>
    /// End to end: every check the add-in ran on a model gives pyRevit's result on the same model
    /// (same counts, same rows with the same elements, same headline). Where pyRevit leaves the
    /// order of tied rows to dictionary order, rows are compared as a set.
    /// </summary>
    [Fact]
    public void Addin_checks_match_pyrevit_checks()
    {
        foreach (string path in Fixtures("preflight"))
        {
            string twin = path.Replace(".preflight.json", ".pyrevit.json");
            if (!File.Exists(twin)) continue;
            ParityFixture cs = Load(path), py = Load(twin);
            if (py.Checks.Count == 0 || cs.Checks.Count == 0) { _out.WriteLine($"{Path.GetFileName(path)}: a version 1 file, no checks to compare."); continue; }
            Assert.Equal(py.ExportView, cs.ExportView);
            Assert.Equal(py.CheckedElements, cs.CheckedElements);

            var failures = new List<string>();
            foreach (Checks.CheckResult p in py.Checks)
            {
                Checks.CheckResult? c = cs.Checks.FirstOrDefault(x => x.Id == p.Id);
                if (c == null) { failures.Add($"{p.Id}: missing from the add-in run"); continue; }
                failures.AddRange(CompareCheck(p, c));
            }
            foreach (string f in failures) _out.WriteLine(f);
            _out.WriteLine($"{Path.GetFileName(path)}: {py.Checks.Count} checks, {failures.Count} differences.");
            Assert.Empty(failures);
        }
    }

    /// <summary>Settings where the C# port deliberately differs from pyRevit (see PreflightChecks.CompareSettings).</summary>
    private static bool SettingDeviation(Checks.CheckRow r) =>
        r.Cells.Count > 2 && (r.Cells[2] == "None" || r.Cells[2].StartsWith("{", StringComparison.Ordinal));

    private static IEnumerable<string> CompareCheck(Checks.CheckResult py, Checks.CheckResult cs)
    {
        string id = py.Id;
        foreach (var kv in py.Counts)
            if (!cs.Counts.TryGetValue(kv.Key, out double v) || Math.Abs(v - kv.Value) > 1e-6)
                yield return $"{id}: count {kv.Key} pyRevit {kv.Value}, add-in {(cs.Counts.TryGetValue(kv.Key, out double w) ? w.ToString() : "missing")}";

        bool settings = id == "export_settings";
        if (!settings)
        {
            if (py.Status != cs.Status) yield return $"{id}: status pyRevit {py.Status}, add-in {cs.Status}";
            if (Headline(id, py.Headline) != Headline(id, cs.Headline)) yield return $"{id}: headline\n  pyRevit {py.Headline}\n  add-in  {cs.Headline}";
        }

        // These three tables have no Status column in pyRevit, so their row status is not compared.
        bool hasStatus = id != "completeness" && id != "values" && id != "agency";
        string Key(Checks.CheckRow r)
        {
            var cells = r.Cells.ToList();
            if (id == "completeness" && cells.Count > 8) cells[8] = cells[8].Split(", ").Length.ToString(); // top-3 ties may pick differently
            return (hasStatus ? Checks.CheckResult.StatusText(r.Status) + " | " : "") + string.Join(" | ", cells) + " | " + string.Join(",", r.Ids.OrderBy(x => x));
        }
        var pyRows = Sorted(py.Rows.Where(r => !settings || !SettingDeviation(r)).Select(Key));
        var csRows = Sorted(cs.Rows.Where(r => !settings || !SettingDeviation(r)).Select(Key));
        foreach (string r in pyRows.Except(csRows).Take(10)) yield return $"{id}: only pyRevit has row {Trim(r)}";
        foreach (string r in csRows.Except(pyRows).Take(10)) yield return $"{id}: only the add-in has row {Trim(r)}";
        if (pyRows.Count != csRows.Count) yield return $"{id}: {pyRows.Count} rows in pyRevit, {csRows.Count} in the add-in";
    }

    /// <summary>The area schemes in the rooms headline come in dictionary order in pyRevit.</summary>
    private static string Headline(string id, string h)
    {
        int i = h.IndexOf("Area schemes: ", StringComparison.Ordinal);
        if (id != "rooms" || i < 0) return h;
        string list = h.Substring(i + 14).TrimEnd('.');
        return h.Substring(0, i + 14) + string.Join(", ", list.Split(", ").OrderBy(x => x, StringComparer.Ordinal)) + ".";
    }

    private static string Trim(string s) => s.Length > 300 ? s.Substring(0, 300) + "…" : s;

    private static string Row(AuditRow r) =>
        string.Join(" | ", ParityFixture.StatusText(r.Status), r.Name, r.Binding, r.Shared, r.UsedBy, r.MissingCategories);

    private static string Binding(ParameterBinding b) =>
        $"{b.Name} | {b.Kind} | {b.IsShared} | {string.Join(",", b.Categories.OrderBy(c => c, StringComparer.Ordinal))}";

    private static string Group((IfcInfo Info, int Count) g) => ParityFixture.Key(g.Info) + " x" + g.Count;

    private static List<string> Sorted(IEnumerable<string> xs) => xs.OrderBy(x => x, StringComparer.Ordinal).ToList();
}
