using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    /// <summary>
    /// A parameter-audit snapshot of one model: the inputs the audit reads from Revit and the
    /// result. pyRevit (tools/parity/...) and the add-in (Shift+Run Checks) both write this
    /// format, so the tests can check (1) the C# audit gives pyRevit's result on pyRevit's
    /// inputs and (2) the C# Revit reader gives the same inputs as pyRevit's.
    /// </summary>
    public sealed class ParityFixture
    {
        public const string Format = "cx-preflight-parity/params-audit";
        /// <summary>2 adds every check's result ("checks") and the export view used.</summary>
        public const int Version = 2;

        /// <summary>Every check's result, as the producer computed it (version 2).</summary>
        public List<Checks.CheckResult> Checks { get; set; } = new List<Checks.CheckResult>();
        public string? ExportView { get; set; }
        /// <summary>Elements in the checks' index (collect_model_elements).</summary>
        public int? CheckedElements { get; set; }

        public string Producer { get; set; } = "";
        public string ModelTitle { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string MappingSha256 { get; set; } = "";
        public string? ChecklistSha256 { get; set; }
        /// <summary>The project log's "setup" and "checklist" parts, as stored in the model.</summary>
        public IDictionary<string, object?> Log { get; set; } = new Dictionary<string, object?>();
        public Dictionary<string, string> CategoryNames { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<ParameterBinding> Bindings { get; set; } = new List<ParameterBinding>();
        /// <summary>Distinct element IFC results with how many elements share each.</summary>
        public List<(IfcInfo Info, int Count)> Index { get; set; } = new List<(IfcInfo, int)>();
        public ParameterAuditResult? Audit { get; set; }
        public double? DurationSeconds { get; set; }

        public int ElementCount => Index.Sum(i => i.Count);

        /// <summary>The index expanded back to one entry per element.</summary>
        public List<IfcInfo> ExpandedIndex() => Index.SelectMany(i => Enumerable.Repeat(i.Info, i.Count)).ToList();

        public static List<(IfcInfo Info, int Count)> Group(IEnumerable<IfcInfo> index) =>
            index.GroupBy(Key)
                .Select(g => (g.First(), g.Count()))
                .OrderBy(x => Key(x.Item1), StringComparer.Ordinal)
                .ToList();

        public static string Key(IfcInfo i) =>
            string.Join("|", i.Entity, i.Subtype ?? "<none>", i.RawSubtype, i.Category, i.Excluded ? "x" : "", i.Source);

        public static string StatusText(AuditStatus s) => s == AuditStatus.Fail ? "fail" : s == AuditStatus.Warn ? "warn" : "pass";

        public string ToJson()
        {
            var root = new Dictionary<string, object?>
            {
                ["format"] = Format,
                ["version"] = Version,
                ["producer"] = Producer,
                ["model"] = new Dictionary<string, object?> { ["title"] = ModelTitle },
                ["createdAt"] = CreatedAt,
                ["durationSeconds"] = DurationSeconds,
                ["ruleset"] = new Dictionary<string, object?> { ["mappingSha256"] = MappingSha256, ["checklistSha256"] = ChecklistSha256 },
                ["log"] = Log,
                ["categoryNames"] = CategoryNames.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
                ["bindings"] = Bindings.Select(b => new Dictionary<string, object?>
                {
                    ["name"] = b.Name,
                    ["kind"] = b.Kind,
                    ["categories"] = b.Categories.OrderBy(c => c, StringComparer.Ordinal).ToList(),
                    ["shared"] = b.IsShared,
                    ["guid"] = b.Guid?.ToString(),
                }).ToList(),
                ["index"] = Index.Select(x => new Dictionary<string, object?>
                {
                    ["entity"] = x.Info.Entity,
                    ["subtype"] = x.Info.Subtype,
                    ["rawSubtype"] = x.Info.RawSubtype,
                    ["category"] = x.Info.Category,
                    ["excluded"] = x.Info.Excluded,
                    ["source"] = x.Info.Source,
                    ["count"] = x.Count,
                }).ToList(),
                ["audit"] = Audit == null ? null : new Dictionary<string, object?>
                {
                    ["total"] = Audit.Total,
                    ["missing"] = Audit.Missing,
                    ["partial"] = Audit.Partial,
                    ["rows"] = Audit.Rows.Select(r => new List<object?> { StatusText(r.Status), r.Name, r.Binding, r.Shared, r.UsedBy, r.MissingCategories }).ToList(),
                },
                ["exportView"] = ExportView,
                ["checkedElements"] = CheckedElements,
                ["checks"] = Checks.Select(c => c.ToJsonObject()).ToList(),
            };
            return MiniJson.Write(root, indent: true);
        }

        public static ParityFixture FromJson(string json)
        {
            var root = MiniJson.Parse(json).Obj() ?? throw new FormatException("Not a JSON object.");
            if (root.Str("format") != Format) throw new FormatException("Not a " + Format + " file.");
            var f = new ParityFixture
            {
                Producer = root.Str("producer") ?? "",
                ModelTitle = root.Get("model").Obj().Str("title") ?? "",
                CreatedAt = root.Str("createdAt") ?? "",
                DurationSeconds = root.Get("durationSeconds") as double?,
                MappingSha256 = root.Get("ruleset").Obj().Str("mappingSha256") ?? "",
                ChecklistSha256 = root.Get("ruleset").Obj().Str("checklistSha256"),
                Log = root.Get("log").Obj() ?? new Dictionary<string, object?>(),
            };
            foreach (var kv in root.Get("categoryNames").Obj() ?? new Dictionary<string, object?>())
                if (kv.Value is string s) f.CategoryNames[kv.Key] = s;
            foreach (var b in root.Objs("bindings"))
                f.Bindings.Add(new ParameterBinding(b.Str("name") ?? "", b.Str("kind") == "Instance", b.Strs("categories"), b.Flag("shared"),
                    Guid.TryParse(b.Str("guid"), out Guid g) ? g : (Guid?)null));
            foreach (var x in root.Objs("index"))
                f.Index.Add((new IfcInfo
                {
                    Entity = x.Str("entity") ?? "",
                    Subtype = x.Str("subtype"),
                    RawSubtype = x.Str("rawSubtype") ?? "",
                    Category = x.Str("category") ?? "",
                    Excluded = x.Flag("excluded"),
                    Source = x.Str("source") ?? "",
                }, (int)(x.Get("count") as double? ?? 0)));
            f.ExportView = root.Str("exportView");
            f.CheckedElements = root.Get("checkedElements") is double ce ? (int)ce : (int?)null;
            foreach (var c in root.Objs("checks")) f.Checks.Add(Core.Checks.CheckResult.FromJsonObject(c));
            var a = root.Get("audit").Obj();
            if (a != null)
            {
                f.Audit = new ParameterAuditResult
                {
                    Total = (int)(a.Get("total") as double? ?? 0),
                    Missing = (int)(a.Get("missing") as double? ?? 0),
                    Partial = (int)(a.Get("partial") as double? ?? 0),
                    Rows = a.List("rows").OfType<List<object?>>().Select(r => new AuditRow
                    {
                        Status = (r[0] as string) == "fail" ? AuditStatus.Fail : (r[0] as string) == "warn" ? AuditStatus.Warn : AuditStatus.Pass,
                        Name = r[1] as string ?? "",
                        Binding = r[2] as string ?? "",
                        Shared = r[3] as string ?? "",
                        UsedBy = r[4] as string ?? "",
                        MissingCategories = r[5] as string ?? "",
                    }).ToList(),
                };
            }
            return f;
        }

        public static string Now() => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
    }
}
