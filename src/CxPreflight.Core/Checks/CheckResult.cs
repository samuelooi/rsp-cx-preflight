using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Checks
{
    /// <summary>pass &lt; info &lt; warn &lt; fail, as pyRevit cxfd/checks.py ORDER.</summary>
    public enum CheckStatus { Pass = 0, Info = 1, Warn = 2, Fail = 3 }

    /// <summary>One table row of a check: status, text cells, and the elements behind it.</summary>
    public sealed class CheckRow
    {
        public CheckRow(CheckStatus status, IEnumerable<string> cells, IReadOnlyList<long>? ids = null)
        {
            Status = status;
            Cells = cells.ToList();
            Ids = ids ?? Array.Empty<long>();
        }

        public CheckStatus Status { get; }
        /// <summary>The row's cells after the status, as pyRevit prints them; element lists are in <see cref="Ids"/>.</summary>
        public IReadOnlyList<string> Cells { get; }
        public IReadOnlyList<long> Ids { get; }
    }

    /// <summary>The result of one check (Python: cxfd.checks.Result).</summary>
    public sealed class CheckResult
    {
        public CheckResult(string id, string title)
        {
            Id = id;
            Title = title;
        }

        public string Id { get; }
        public string Title { get; }
        public CheckStatus Status { get; set; } = CheckStatus.Pass;
        public string Headline { get; set; } = "";
        public List<string> Columns { get; } = new List<string>();
        public List<CheckRow> Rows { get; } = new List<CheckRow>();
        public List<string> Notes { get; } = new List<string>();
        public Dictionary<string, double> Counts { get; } = new Dictionary<string, double>(StringComparer.Ordinal);

        public void Escalate(CheckStatus s)
        {
            if (s > Status) Status = s;
        }

        public double Count(string key) => Counts.TryGetValue(key, out double v) ? v : 0;

        public static string StatusText(CheckStatus s) => s.ToString().ToLowerInvariant();

        public static CheckStatus ParseStatus(string? s) => s switch
        {
            "fail" => CheckStatus.Fail,
            "warn" => CheckStatus.Warn,
            "info" => CheckStatus.Info,
            _ => CheckStatus.Pass,
        };

        public Dictionary<string, object?> ToJsonObject() => new Dictionary<string, object?>
        {
            ["id"] = Id,
            ["title"] = Title,
            ["status"] = StatusText(Status),
            ["headline"] = Headline,
            ["counts"] = Counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
            ["notes"] = Notes,
            ["rows"] = Rows.Select(r => new Dictionary<string, object?>
            {
                ["status"] = StatusText(r.Status),
                ["cells"] = r.Cells,
                ["ids"] = r.Ids,
            }).ToList(),
        };

        public static CheckResult FromJsonObject(IDictionary<string, object?> o)
        {
            var r = new CheckResult(o.Str("id") ?? "", o.Str("title") ?? "")
            {
                Status = ParseStatus(o.Str("status")),
                Headline = o.Str("headline") ?? "",
            };
            foreach (var kv in o.Get("counts").Obj() ?? new Dictionary<string, object?>())
                if (kv.Value is double d) r.Counts[kv.Key] = d;
            r.Notes.AddRange(o.Strs("notes"));
            foreach (var row in o.Objs("rows"))
                r.Rows.Add(new CheckRow(ParseStatus(row.Str("status")), row.Strs("cells"),
                    row.List("ids").OfType<double>().Select(x => (long)x).ToList()));
            return r;
        }
    }

    /// <summary>Python-compatible number formatting, so results read the same as pyRevit's.</summary>
    public static class Py
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>'{:.Nf}'</summary>
        public static string F(double v, int decimals) => v.ToString("F" + decimals, Inv);

        /// <summary>'{:g}': 6 significant digits, no trailing zeros.</summary>
        public static string G(double v)
        {
            return v.ToString("G6", Inv).Replace("E", "e"); // .NET writes 1E+06, Python 1e+06
        }

        /// <summary>str(int)</summary>
        public static string I(long v) => v.ToString(Inv);

        /// <summary>round(x, 0) in IronPython 2.7: half away from zero.</summary>
        public static double Round0(double v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);

        /// <summary>str(float) for the rare raw-double fallback.</summary>
        public static string FloatStr(double v)
        {
            string s = v.ToString("R", Inv);
            return s.Contains(".") || s.Contains("E") || s.Contains("N") || s.Contains("I") ? s : s + ".0";
        }
    }
}
