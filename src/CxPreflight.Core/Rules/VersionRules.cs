using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    /// <summary>
    /// Minimum Revit build and IFC exporter per Revit version (K-15, K-16), from Rules/versions.json:
    /// <code>
    /// { "exporter_download": "https://…", "revit_download": "https://…",
    ///   "revit": { "2025": { "ifc_exporter_min": "25.4.50.6", "revit_build_min": null } } }
    /// </code>
    /// A version with no minimum is reported, not blocked: only Samuel sets the minimums.
    /// </summary>
    public sealed class VersionRules
    {
        public const string FileName = "versions.json";

        public string ExporterDownload { get; private set; } = "https://github.com/Autodesk/revit-ifc/releases";
        public string RevitDownload { get; private set; } = "https://manage.autodesk.com/products/updates";
        private readonly Dictionary<string, (string? Exporter, string? Build)> _min = new Dictionary<string, (string?, string?)>(StringComparer.Ordinal);

        public string? ExporterMin(string revitVersion) => _min.TryGetValue(revitVersion, out var m) ? m.Exporter : null;
        public string? RevitBuildMin(string revitVersion) => _min.TryGetValue(revitVersion, out var m) ? m.Build : null;

        public static VersionRules Parse(string json)
        {
            var r = new VersionRules();
            IDictionary<string, object?>? o = MiniJson.Parse(json).Obj();
            if (o.Str("exporter_download") is string ed && ed.Length > 0) r.ExporterDownload = ed;
            if (o.Str("revit_download") is string rd && rd.Length > 0) r.RevitDownload = rd;
            foreach (var kv in o.Get("revit").Obj() ?? new Dictionary<string, object?>())
            {
                var v = kv.Value.Obj();
                r._min[kv.Key] = (Blank(v.Str("ifc_exporter_min")), Blank(v.Str("revit_build_min")));
            }
            return r;
        }

        /// <summary>The rules folder's versions.json; the K-16 default (2025: 25.4.50.6) when there is none.</summary>
        public static VersionRules Load(string rulesDir)
        {
            string p = Path.Combine(rulesDir, FileName);
            try
            {
                if (File.Exists(p)) return Parse(File.ReadAllText(p, Encoding.UTF8));
            }
            catch (Exception) { /* a broken file falls back to the ruling */ }
            var r = new VersionRules();
            r._min["2025"] = ("25.4.50.6", null);
            return r;
        }

        /// <summary>-1, 0 or 1; dotted numbers compared part by part ("25.4.50.6" &lt; "25.4.50.10").</summary>
        public static int Compare(string a, string b)
        {
            string[] x = a.Trim().Split('.'), y = b.Trim().Split('.');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                long p = i < x.Length && long.TryParse(x[i], out long px) ? px : 0;
                long q = i < y.Length && long.TryParse(y[i], out long qy) ? qy : 0;
                if (p != q) return p < q ? -1 : 1;
            }
            return 0;
        }

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s!.Trim();
    }
}
