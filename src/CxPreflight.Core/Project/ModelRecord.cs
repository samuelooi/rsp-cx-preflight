using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// models/&lt;file id&gt;.json: what Preflight last found in one Revit file, in CX Radar's model-record
    /// shape (identity with the element sketch, storeys, georef, checks) plus Preflight's own part
    /// (readiness, fill split, edition, optional list). One writer: the Preflight that checked it.
    /// </summary>
    public sealed class ModelRecord
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string CheckedAt { get; set; } = "";
        public string CheckedBy { get; set; } = "";
        public string Edition { get; set; } = "";
        public List<uint> Sketch { get; } = new List<uint>();
        public int Exported { get; set; }
        public int Percent { get; set; }
        public string Verdict { get; set; } = "";
        public bool Ready { get; set; }
        public int FillTotal { get; set; }
        public int FillFilled { get; set; }
        public int FillAccepted { get; set; }
        public int FillMissing { get; set; }
        public string OptionalKey { get; set; } = "";
        /// <summary>Levels: name, elevation in mm (project), building storey or not.</summary>
        public List<(string Name, double ElevationMm, bool Storey)> Levels { get; } = new List<(string, double, bool)>();

        public DateTime? CheckedTime =>
            DateTime.TryParse(CheckedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime t) ? t : (DateTime?)null;

        /// <summary>Builds the record from one run. <paramref name="exportGuids"/>: the GlobalIds of the elements the IFC will carry.</summary>
        public static ModelRecord From(string fileId, ModelFacts m, StageReport st, string edition, string optionalKey,
            IEnumerable<string> exportGuids, string user, DateTime now)
        {
            var r = new ModelRecord
            {
                Id = fileId,
                Name = Rules.FileSettingsStore.ModelKey(m.Title),
                CheckedAt = now.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
                CheckedBy = user,
                Edition = edition,
                Exported = StageBuilder.Exported(m).Count(),
                Percent = st.Percent,
                Verdict = st.Verdict,
                Ready = st.IsReady,
                FillTotal = st.Fill.Total,
                FillFilled = st.Fill.Filled,
                FillAccepted = st.Fill.Accepted,
                FillMissing = st.Fill.Missing,
                OptionalKey = optionalKey,
            };
            var spatial = new[] { m.ProjectGuid, m.SiteGuid, m.BuildingGuid }.Concat(m.Levels.Where(l => l.IsBuildingStory).Select(l => l.Guid));
            r.Sketch.AddRange(ModelIdentity.Sketch(exportGuids.Concat(spatial)));
            foreach (LevelFact l in m.Levels.OrderBy(l => l.Elevation)) r.Levels.Add((l.Name, l.ProjectElevationMm, l.IsBuildingStory));
            r._facts = m;
            r._stages = st;
            return r;
        }

        private ModelFacts? _facts;
        private StageReport? _stages;

        public string ToJson()
        {
            ModelFacts? m = _facts;
            var storeys = Levels.Where(l => l.Storey).Select(l => (object?)new Dictionary<string, object?>
            {
                ["name"] = l.Name,
                ["elevation"] = Math.Round(l.ElevationMm, 1),
                ["globalId"] = m?.Levels.FirstOrDefault(x => x.Name == l.Name)?.Guid,
            }).ToList();
            var doc = new Dictionary<string, object?>
            {
                ["id"] = Id,
                ["name"] = Name + ".ifc",
                ["source"] = "preflight",
                ["identity"] = new Dictionary<string, object?>
                {
                    ["sketch"] = Sketch.Select(h => (object?)(double)h).ToList(),
                    ["projectGuid"] = Empty(m?.ProjectGuid),
                    ["siteGuids"] = List(m?.SiteGuid),
                    ["buildingGuids"] = List(m?.BuildingGuid),
                    ["storeyGuids"] = m == null ? new List<object?>() : m.Levels.Where(l => l.IsBuildingStory && l.Guid.Length > 0).Select(l => (object?)l.Guid).OrderBy(g => (string)g!, StringComparer.Ordinal).ToList(),
                    ["headerName"] = Name + ".ifc",
                    ["authoringTool"] = "Autodesk Revit " + (m?.RevitVersion ?? "") + " · CX Preflight",
                    ["elements"] = (double)Exported,
                    ["storeyCount"] = (double)storeys.Count,
                },
                ["checkedAt"] = CheckedAt,
                ["elements"] = (double)Exported,
                ["storeys"] = storeys,
                ["georef"] = m == null ? null : new Dictionary<string, object?>
                {
                    ["eastings"] = m.BasePointE,
                    ["northings"] = m.BasePointN,
                    ["orthogonalHeight"] = m.BasePointZ,
                },
                ["dashboard"] = new List<object?>(),
                ["checks"] = _stages == null ? new List<object?>() : _stages.Stages.SelectMany(s => s.Items).Concat(_stages.Warnings)
                    .Select(i => (object?)new Dictionary<string, object?>
                    {
                        ["id"] = "preflight." + i.Id,
                        ["title"] = i.Name,
                        ["authority"] = "Preflight",
                        ["status"] = i.Status == CheckStatus.Fail ? "fail" : i.Status == CheckStatus.Warn ? "warn" : "pass",
                        ["fail"] = i.Status == CheckStatus.Fail ? (double)i.Ids.Count : 0.0,
                        ["warn"] = i.Status == CheckStatus.Warn ? (double)i.Ids.Count : 0.0,
                        ["scope"] = "file",
                    }).ToList(),
                ["findings"] = new List<object?>(),
                ["findingsTruncated"] = 0.0,
                ["preflight"] = new Dictionary<string, object?>
                {
                    ["checkedBy"] = CheckedBy,
                    ["edition"] = Edition,
                    ["revitPath"] = m?.PathName ?? "",
                    ["exported"] = (double)Exported,
                    ["readiness"] = new Dictionary<string, object?>
                    {
                        ["percent"] = (double)Percent,
                        ["verdict"] = Verdict,
                        ["ready"] = Ready,
                        ["stages"] = _stages?.Stages.Select(s => (object?)new Dictionary<string, object?> { ["name"] = s.Name, ["done"] = s.Done, ["open"] = (double)s.Open }).ToList(),
                        ["score"] = _stages?.Score.Select(p => (object?)new Dictionary<string, object?> { ["name"] = p.Name, ["weight"] = p.Weight, ["earned"] = Math.Round(p.Earned, 2) }).ToList(),
                    },
                    ["fill"] = new Dictionary<string, object?>
                    {
                        ["total"] = (double)FillTotal,
                        ["filled"] = (double)FillFilled,
                        ["accepted"] = (double)FillAccepted,
                        ["missing"] = (double)FillMissing,
                        ["byRule"] = _stages?.Fill.ByRule.ToDictionary(kv => kv.Key, kv => (object?)(double)kv.Value),
                        ["optional"] = _stages?.Fill.Optional.Cast<object?>().ToList(),
                    },
                    ["optionalKey"] = OptionalKey,
                    ["levels"] = Levels.Select(l => (object?)new Dictionary<string, object?> { ["name"] = l.Name, ["elevationMm"] = Math.Round(l.ElevationMm, 1), ["storey"] = l.Storey }).ToList(),
                },
            };
            return MiniJson.Write(doc, indent: true) + "\n";
        }

        public static ModelRecord Parse(string json)
        {
            var o = MiniJson.Parse(json).Obj() ?? throw new FormatException("Not a model record.");
            var pf = o.Get("preflight").Obj();
            var rd = pf.Get("readiness").Obj();
            var fill = pf.Get("fill").Obj();
            var r = new ModelRecord
            {
                Id = o.Str("id") ?? "",
                Name = (o.Str("name") ?? "").Replace(".ifc", ""),
                CheckedAt = o.Str("checkedAt") ?? "",
                CheckedBy = pf.Str("checkedBy") ?? "",
                Edition = pf.Str("edition") ?? "",
                Exported = (int)(pf.Get("exported") as double? ?? o.Get("elements") as double? ?? 0),
                Percent = (int)(rd.Get("percent") as double? ?? 0),
                Verdict = rd.Str("verdict") ?? "",
                Ready = rd.Get("ready") is bool b && b,
                FillTotal = (int)(fill.Get("total") as double? ?? 0),
                FillFilled = (int)(fill.Get("filled") as double? ?? 0),
                FillAccepted = (int)(fill.Get("accepted") as double? ?? 0),
                FillMissing = (int)(fill.Get("missing") as double? ?? 0),
                OptionalKey = pf.Str("optionalKey") ?? "",
            };
            foreach (object? h in o.Get("identity").Obj().List("sketch")) if (h is double d) r.Sketch.Add((uint)d);
            foreach (var l in pf.Objs("levels"))
                r.Levels.Add((l.Str("name") ?? "", l.Get("elevationMm") as double? ?? 0, l.Get("storey") is bool s && s));
            return r;
        }

        private static object? Empty(string? s) => string.IsNullOrEmpty(s) ? null : s;
        private static List<object?> List(string? s) => string.IsNullOrEmpty(s) ? new List<object?>() : new List<object?> { s };
    }
}
