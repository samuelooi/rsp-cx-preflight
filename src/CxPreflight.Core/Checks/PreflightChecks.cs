using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Rules;

namespace CxPreflight.Core.Checks
{
    /// <summary>
    /// The Preflight checks, ported from pyRevit cxfd/checks.py (and ifcexport.py for the
    /// export settings). Each takes plain model facts and returns a CheckResult with the same
    /// rows, counts and headline as the pyRevit version. Nothing here changes the model.
    /// Where pyRevit leaves the order of tied rows to dictionary order, ties are broken by
    /// text here so the output is stable.
    /// </summary>
    public static class PreflightChecks
    {
        private static readonly string[] NumericTypes = { "Length", "Area", "Volume", "Real", "Integer", "VolumetricFlowRate" };
        private static readonly HashSet<string> SpatialCategories = new HashSet<string>(StringComparer.Ordinal) { "OST_Rooms", "OST_Areas", "OST_MEPSpaces" };

        // ── Values: is a filled value acceptable? (checks.validate) ─────────────
        public static (bool Ok, string? Expected) Validate(CxMapping cfg, CxParam p, ParamValue v)
        {
            string text = v.Text ?? "";
            if (p.Range is { } rng)
            {
                double? num = v.Storage == ParamStorage.Double || v.Storage == ParamStorage.Integer ? v.Number : ParseFloat(text);
                if (num == null) return (false, $"a number from {Py.G(rng.Min)} to {Py.G(rng.Max)}");
                if (rng.Min <= num && num <= rng.Max) return (true, null);
                return (false, $"from {Py.G(rng.Min)} to {Py.G(rng.Max)}");
            }
            string? ptype = p.PropertyType;
            if (ptype == "Boolean")
            {
                if (v.IsYesNo) return (true, null);
                string u = text.Trim().ToUpperInvariant();
                return (u == "TRUE" || u == "FALSE", "TRUE or FALSE");
            }
            bool numeric = ptype != null && Array.IndexOf(NumericTypes, ptype) >= 0;
            IReadOnlyList<string>? acc = cfg.Accepted(p);
            if (acc != null && acc.Count > 0 && !numeric)
            {
                string t = text.Trim().ToLowerInvariant();
                if (acc.Any(a => a.Trim().ToLowerInvariant() == t)) return (true, null);
                return acc.Count <= 4 ? (false, string.Join(" / ", acc)) : (false, $"one of {acc.Count} accepted values");
            }
            if (numeric)
            {
                if (v.Storage == ParamStorage.Double || v.Storage == ParamStorage.Integer) return (true, null);
                return ParseFloat(text) != null ? (true, null) : (false, "a number" + (string.IsNullOrEmpty(p.Unit) ? "" : " in " + p.Unit));
            }
            return (true, null);
        }

        private static double? ParseFloat(string text) =>
            double.TryParse(text.Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : (double?)null;

        // ── Completeness + values + agency summary, one pass (checks.scan) ──────
        private sealed class Group
        {
            public int Elems, Slots, Filled, Blank, Unbound, Deliberate;
            public readonly List<long> GapIds = new List<long>();
            public readonly Dictionary<string, int> Missed = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        private sealed class Invalid
        {
            public string Expected = "";
            public readonly SortedSet<string> Entities = new SortedSet<string>(StringComparer.Ordinal);
            public readonly List<long> Ids = new List<long>();
        }

        public static (CheckResult Completeness, CheckResult Values, CheckResult Agency) Scan(ModelFacts m, Requirements req)
        {
            CxMapping cfg = req.Mapping;
            var groups = new Dictionary<(string, string), Group>();
            var invalid = new Dictionary<(string, string), Invalid>();
            var agency = new Dictionary<string, int[]>(StringComparer.Ordinal);
            int noSubtype = 0;

            foreach (ElementRecord e in m.Elements)
            {
                IfcInfo info = e.Info;
                if (info.Excluded || !cfg.Entities.Contains(info.Entity)) continue;
                if (string.IsNullOrEmpty(info.Subtype)) { noSubtype++; continue; }
                IReadOnlyList<CxParam> reqs = req.Required(info.Entity, info.Subtype);
                if (reqs.Count == 0) continue;
                var key = (info.Entity, info.Subtype!);
                if (!groups.TryGetValue(key, out Group? g)) groups[key] = g = new Group();
                g.Elems++;
                m.NotRequired.TryGetValue(e.UniqueId, out HashSet<string>? marks);
                bool gap = false;
                foreach (CxParam p in reqs)
                {
                    string name = p.PropertyName;
                    ParamValue v = e.Values.TryGetValue(name, out ParamValue? pv) ? pv : ParamValue.Unbound;
                    g.Slots++;
                    var ags = p.Agency.Count > 0 ? p.Agency : new[] { "-" };
                    foreach (string a in ags)
                    {
                        if (!agency.TryGetValue(a, out int[]? c)) agency[a] = c = new int[4];
                        c[0]++;
                    }
                    if (v.State == "filled")
                    {
                        g.Filled++;
                        var (ok, expected) = Validate(cfg, p, v);
                        foreach (string a in ags) agency[a][ok ? 1 : 3]++;
                        if (!ok)
                        {
                            var k = (name, v.Text ?? "");
                            if (!invalid.TryGetValue(k, out Invalid? iv)) invalid[k] = iv = new Invalid { Expected = expected ?? "" };
                            iv.Entities.Add(info.Label);
                            iv.Ids.Add(e.Id);
                        }
                    }
                    else if (marks != null && marks.Contains(name))
                    {
                        g.Deliberate++;
                        foreach (string a in ags) agency[a][1]++;
                    }
                    else
                    {
                        if (v.State == "blank") g.Blank++; else g.Unbound++;
                        g.Missed[name] = g.Missed.TryGetValue(name, out int n) ? n + 1 : 1;
                        gap = true;
                        foreach (string a in ags) agency[a][2]++;
                    }
                }
                if (gap) g.GapIds.Add(e.Id);
            }

            // completeness
            var comp = new CheckResult("completeness", "Completeness by IFC class");
            comp.Columns.AddRange(new[] { "IFC class", "Elements", "Required values", "Filled", "Not required",
                "Blank", "Param not bound", "Complete", "Most-missed parameters", "Elements with gaps" });
            int totSlots = 0, totOk = 0, totBlank = 0, totUnbound = 0;
            foreach (var kv in groups.OrderBy(kv => (kv.Value.Filled + kv.Value.Deliberate) / (double)(kv.Value.Slots == 0 ? 1 : kv.Value.Slots))
                         .ThenBy(kv => kv.Key.Item1 + "." + kv.Key.Item2, StringComparer.Ordinal))
            {
                Group g = kv.Value;
                int ok = g.Filled + g.Deliberate;
                double pct = g.Slots > 0 ? 100.0 * ok / g.Slots : 100.0;
                string missed = string.Join(", ", g.Missed.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal)
                    .Take(3).Select(x => $"{x.Key} ({x.Value})"));
                comp.Rows.Add(new CheckRow(CheckStatus.Pass, new[]
                {
                    kv.Key.Item1 + "." + kv.Key.Item2, Py.I(g.Elems), Py.I(g.Slots), Py.I(g.Filled), Py.I(g.Deliberate),
                    Py.I(g.Blank), Py.I(g.Unbound), Py.F(pct, 0) + "%", missed,
                }, g.GapIds));
                totSlots += g.Slots; totOk += ok; totBlank += g.Blank; totUnbound += g.Unbound;
            }
            double overall = totSlots > 0 ? 100.0 * totOk / totSlots : 100.0;
            comp.Counts["slots"] = totSlots;
            comp.Counts["ok"] = totOk;
            comp.Counts["blank"] = totBlank;
            comp.Counts["unbound"] = totUnbound;
            comp.Counts["pct"] = overall;
            comp.Counts["no_subtype"] = noSubtype;
            comp.Counts["classes"] = groups.Count;
            comp.Headline = $"{Py.F(overall, 1)}% complete: {totOk} of {totSlots} required values filled or marked not required, across {groups.Count} IFC classes.";
            if (totBlank > 0 || totUnbound > 0) comp.Escalate(CheckStatus.Fail);
            if (totUnbound > 0) comp.Notes.Add($"{totUnbound} required values have no parameter bound at all. Run Load Parameters.");
            if (noSubtype > 0)
            {
                comp.Escalate(CheckStatus.Warn);
                comp.Notes.Add($"{noSubtype} elements of CX classes have no recognised subtype, so their requirements are unknown. See IFC Class Mapping.");
            }
            if (groups.Count == 0)
            {
                comp.Status = CheckStatus.Info;
                comp.Headline = "No elements in this model map to an IFC-SG class in scope.";
            }

            // values
            var vals = new CheckResult("values", "Values check");
            vals.Columns.AddRange(new[] { "Parameter", "Value found", "Expected", "IFC classes", "Count", "Elements" });
            foreach (var kv in invalid.OrderByDescending(kv => kv.Value.Ids.Count).ThenBy(kv => kv.Key.Item1, StringComparer.Ordinal).ThenBy(kv => kv.Key.Item2, StringComparer.Ordinal))
                vals.Rows.Add(new CheckRow(CheckStatus.Fail, new[]
                {
                    kv.Key.Item1, kv.Key.Item2, kv.Value.Expected, string.Join(", ", kv.Value.Entities), Py.I(kv.Value.Ids.Count),
                }, kv.Value.Ids));
            int nBad = invalid.Values.Sum(iv => iv.Ids.Count);
            vals.Counts["invalid"] = nBad;
            if (nBad > 0)
            {
                vals.Escalate(CheckStatus.Fail);
                vals.Headline = $"{nBad} filled values do not match the IFC-SG accepted values or type.";
            }
            else vals.Headline = "All filled values match the IFC-SG accepted values and types.";

            // agency
            var ag = new CheckResult("agency", "Agency summary (URA / BCA and others in scope)");
            ag.Columns.AddRange(new[] { "Agency", "Required values", "Valid", "Missing", "Invalid", "Score" });
            foreach (var kv in agency.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                int[] c = kv.Value;
                bool bad = c[2] > 0 || c[3] > 0;
                ag.Rows.Add(new CheckRow(bad ? CheckStatus.Fail : CheckStatus.Pass, new[]
                {
                    kv.Key, Py.I(c[0]), Py.I(c[1]), Py.I(c[2]), Py.I(c[3]), Py.F(c[0] > 0 ? 100.0 * c[1] / c[0] : 100, 0) + "%",
                }));
                if (bad) ag.Escalate(CheckStatus.Fail);
                ag.Counts["required:" + kv.Key] = c[0];
                ag.Counts["valid:" + kv.Key] = c[1];
            }
            ag.Headline = "Scope: " + req.Scope.Describe();
            return (comp, vals, ag);
        }

        // ── IFC class mapping (checks.mapping_check) ────────────────────────────
        public static CheckResult Mapping(ModelFacts m, CxMapping cfg)
        {
            var groups = new Dictionary<(CheckStatus, string, string, string, string), List<long>>();
            int excluded = 0;
            var unchecked_ = new Dictionary<string, int>(StringComparer.Ordinal);

            void Add(CheckStatus s, string issue, ElementRecord e)
            {
                var k = (s, issue, e.CategoryName, e.Label, e.Info.Label.Length > 0 ? e.Info.Label : "-");
                if (!groups.TryGetValue(k, out var ids)) groups[k] = ids = new List<long>();
                ids.Add(e.Id);
            }

            foreach (ElementRecord e in m.Elements)
            {
                IfcInfo info = e.Info;
                if (info.Excluded) { excluded++; continue; }
                if (e.IsInPlace) Add(CheckStatus.Warn, "In-place family (hard to map and fill consistently)", e);
                if (info.Entity == "IfcBuildingElementProxy" && string.IsNullOrEmpty(info.Subtype))
                    Add(CheckStatus.Fail, "Exports as IfcBuildingElementProxy with no CX subtype", e);
                else if (cfg.Entities.Contains(info.Entity) && string.IsNullOrEmpty(info.Subtype))
                {
                    if (info.RawSubtype.Length > 0) Add(CheckStatus.Fail, $"Subtype \"{info.RawSubtype}\" is not valid for {info.Entity}", e);
                    else Add(CheckStatus.Warn, "No CX subtype set (Predefined Type or ObjectType)", e);
                }
                else if (info.Entity.Length == 0)
                    Add(CheckStatus.Info, "Category has no default IFC class here; check the export category mapping", e);
                else if (!cfg.Entities.Contains(info.Entity))
                    unchecked_[info.Entity] = unchecked_.TryGetValue(info.Entity, out int n) ? n + 1 : 1;
            }

            var res = new CheckResult("mapping", "IFC class mapping");
            res.Columns.AddRange(new[] { "Status", "Issue", "Category", "Family : Type", "Exports as", "Count", "Elements" });
            foreach (var kv in groups.OrderByDescending(kv => kv.Key.Item1).ThenByDescending(kv => kv.Value.Count)
                         .ThenBy(kv => kv.Key.Item2 + "|" + kv.Key.Item3 + "|" + kv.Key.Item4 + "|" + kv.Key.Item5, StringComparer.Ordinal))
            {
                res.Rows.Add(new CheckRow(kv.Key.Item1, new[] { kv.Key.Item2, kv.Key.Item3, kv.Key.Item4, kv.Key.Item5, Py.I(kv.Value.Count) }, kv.Value));
                res.Escalate(kv.Key.Item1);
            }
            int fails = groups.Where(kv => kv.Key.Item1 == CheckStatus.Fail).Sum(kv => kv.Value.Count);
            int warns = groups.Where(kv => kv.Key.Item1 == CheckStatus.Warn).Sum(kv => kv.Value.Count);
            res.Counts["fail"] = fails;
            res.Counts["warn"] = warns;
            res.Counts["excluded"] = excluded;
            res.Headline = $"{fails} elements will export with the wrong or no CX class, {warns} need a subtype or review.";
            if (unchecked_.Count > 0)
                res.Notes.Add("Not in the IFC-SG mapping (not checked by CX): " + string.Join(", ",
                    unchecked_.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ({kv.Value})")));
            if (excluded > 0) res.Notes.Add($"{excluded} elements are set not to export and were skipped.");
            return res;
        }

        /// <summary>Elements whose class or subtype is wrong or missing (fails, plus "No CX subtype set"): readiness B.</summary>
        public static HashSet<long> Misclassified(CheckResult mapping) =>
            new HashSet<long>(mapping.Rows
                .Where(r => r.Status == CheckStatus.Fail || r.Cells[0].StartsWith("No CX subtype", StringComparison.Ordinal))
                .SelectMany(r => r.Ids));

        // ── Rooms, areas and spaces (checks.rooms_check) ────────────────────────
        public static CheckResult Rooms(ModelFacts m)
        {
            var issues = new Dictionary<(CheckStatus, string), List<long>>();
            void Add(CheckStatus s, string issue, long id)
            {
                if (!issues.TryGetValue((s, issue), out var ids)) issues[(s, issue)] = ids = new List<long>();
                ids.Add(id);
            }

            var numbers = new Dictionary<(long, string), List<long>>();
            foreach (SpatialFact r in m.Rooms)
            {
                if (!r.Placed) { Add(CheckStatus.Warn, "Unplaced room (not exported)", r.Id); continue; }
                if (r.Area <= 0) Add(CheckStatus.Fail, "Not enclosed or redundant room (no area, exports without geometry)", r.Id);
                if (r.Name.Length == 0) Add(CheckStatus.Warn, "Room without a name", r.Id);
                var key = (r.LevelId, r.Number);
                if (!numbers.TryGetValue(key, out var ids)) numbers[key] = ids = new List<long>();
                ids.Add(r.Id);
            }
            foreach (var ids in numbers.Values.Where(v => v.Count > 1))
                foreach (long i in ids) Add(CheckStatus.Warn, "Duplicate room number on the same level", i);

            var schemes = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (SpatialFact a in m.Areas)
            {
                schemes[a.Scheme] = schemes.TryGetValue(a.Scheme, out int n) ? n + 1 : 1;
                if (!a.Placed) Add(CheckStatus.Warn, $"Unplaced area ({a.Scheme})", a.Id);
                else if (a.Area <= 0) Add(CheckStatus.Fail, $"Not enclosed area ({a.Scheme})", a.Id);
            }

            var res = new CheckResult("rooms", "Rooms and spaces");
            res.Columns.AddRange(new[] { "Status", "Issue", "Count", "Elements" });
            foreach (var kv in issues.OrderByDescending(kv => kv.Key.Item1).ThenBy(kv => kv.Key.Item2, StringComparer.Ordinal))
            {
                res.Rows.Add(new CheckRow(kv.Key.Item1, new[] { kv.Key.Item2, Py.I(kv.Value.Count) }, kv.Value));
                res.Escalate(kv.Key.Item1);
            }
            int withIssues = issues.Values.Sum(v => v.Count);
            res.Counts["rooms"] = m.Rooms.Count;
            res.Counts["areas"] = m.Areas.Count;
            res.Counts["issues"] = withIssues;
            string sch = string.Join(", ", schemes.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} ({kv.Value})"));
            res.Headline = $"{m.Rooms.Count} rooms checked, {withIssues} with issues. Area schemes: {(sch.Length > 0 ? sch : "none")}.";
            res.Notes.Add("SpaceName, OccupancyType and other room values are checked in the Values Check.");
            return res;
        }

        /// <summary>Rooms and areas with no issue at all, and the total: readiness D.</summary>
        public static (int Valid, int Total) ValidSpaces(ModelFacts m, CheckResult rooms)
        {
            int total = m.Rooms.Count + m.Areas.Count;
            int bad = rooms.Rows.SelectMany(r => r.Ids).Distinct().Count();
            return (Math.Max(0, total - bad), total);
        }

        // ── Levels and coordinates (checks.levels_coords_check) ─────────────────
        private static readonly (double, double) Svy21E = (1000.0, 60000.0);
        private static readonly (double, double) Svy21N = (10000.0, 60000.0);

        public static CheckResult LevelsAndCoordinates(ModelFacts m)
        {
            var res = new CheckResult("levels", "Levels and coordinates");
            res.Columns.AddRange(new[] { "Status", "Item", "Detail", "Elements" });

            var perLevel = new Dictionary<long, List<long>>();
            foreach (ElementRecord e in m.Elements)
                if (e.LevelId is long lid && lid != -1)
                {
                    if (!perLevel.TryGetValue(lid, out var ids)) perLevel[lid] = ids = new List<long>();
                    ids.Add(e.Id);
                }

            var elevSeen = new Dictionary<double, string>();
            int storeys = 0;
            foreach (LevelFact l in m.Levels.OrderBy(l => l.Elevation)) // stable, as Python's sorted
            {
                perLevel.TryGetValue(l.Id, out var ids);
                ids ??= new List<long>();
                double elev = l.ProjectElevationMm;
                if (l.IsBuildingStory)
                {
                    storeys++;
                    double k = Py.Round0(elev);
                    if (elevSeen.TryGetValue(k, out string? other))
                    {
                        res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "Level " + l.Name, $"Same elevation as storey \"{other}\" ({Py.F(elev, 0)} mm)" }));
                        res.Escalate(CheckStatus.Warn);
                    }
                    elevSeen[k] = l.Name;
                    if (ids.Count == 0)
                        res.Rows.Add(new CheckRow(CheckStatus.Info, new[] { "Level " + l.Name, $"Building storey with no model elements ({Py.F(elev, 0)} mm)" }));
                }
                else if (ids.Count > 0)
                {
                    res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "Level " + l.Name, $"Not a building storey but hosts {ids.Count} elements; they export into the storey below" }, ids));
                    res.Escalate(CheckStatus.Warn);
                }
            }
            if (storeys == 0)
            {
                res.Rows.Add(new CheckRow(CheckStatus.Fail, new[] { "Levels", "No level is marked as a building storey" }));
                res.Escalate(CheckStatus.Fail);
            }

            double e_ = m.BasePointE, n_ = m.BasePointN;
            string detail = $"E {Py.F(e_, 3)} m, N {Py.F(n_, 3)} m, elevation {Py.F(m.BasePointZ, 3)} m, angle to true north {Py.F(m.AngleToTrueNorth, 2)} deg";
            if (Math.Abs(e_) < 0.001 && Math.Abs(n_) < 0.001)
            {
                res.Rows.Add(new CheckRow(CheckStatus.Fail, new[] { "Project base point", "At 0,0 in shared coordinates: model is not georeferenced to SVY21. " + detail }));
                res.Escalate(CheckStatus.Fail);
            }
            else if (!(Svy21E.Item1 <= e_ && e_ <= Svy21E.Item2 && Svy21N.Item1 <= n_ && n_ <= Svy21N.Item2))
            {
                res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "Project base point", "Outside the usual SVY21 range for Singapore. " + detail }));
                res.Escalate(CheckStatus.Warn);
            }
            else res.Rows.Add(new CheckRow(CheckStatus.Pass, new[] { "Project base point", detail }));

            if (m.Latitude is double lat && m.Longitude is double lon)
            {
                string txt = $"Latitude {Py.F(lat, 5)}, longitude {Py.F(lon, 5)} ({m.PlaceName})";
                if (1.1 <= lat && lat <= 1.5 && 103.5 <= lon && lon <= 104.2)
                    res.Rows.Add(new CheckRow(CheckStatus.Pass, new[] { "Site location", txt }));
                else
                {
                    res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "Site location", "Not in Singapore. " + txt }));
                    res.Escalate(CheckStatus.Warn);
                }
            }
            if (m.LinkInstances > 0)
                res.Rows.Add(new CheckRow(CheckStatus.Info, new[] { "Linked models", $"{m.LinkInstances} link instances; check they share the same coordinates." }));
            res.Counts["levels"] = m.Levels.Count;
            res.Counts["storeys"] = storeys;
            res.Headline = $"{m.Levels.Count} levels ({storeys} building storeys). Project base point E {Py.F(e_, 1)}, N {Py.F(n_, 1)}.";
            return res;
        }

        /// <summary>Readiness A4: the project base point is georeferenced within the SVY21 range.</summary>
        public static bool CoordinatesOk(CheckResult levels) =>
            levels.Rows.Any(r => r.Cells[0] == "Project base point" && r.Status == CheckStatus.Pass);

        // ── IFC GUID stability (checks.guid_check) ──────────────────────────────
        public static CheckResult Guids(ModelFacts m)
        {
            var res = new CheckResult("guid", "IFC GUID stability");
            res.Columns.AddRange(new[] { "Status", "Issue", "IfcGUID", "Count", "Elements" });
            var seen = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            var missing = new List<long>();
            foreach (ElementRecord e in m.Elements)
            {
                if (e.Info.Excluded) continue;
                if (e.IfcGuid.Length == 0) missing.Add(e.Id);
                else
                {
                    if (!seen.TryGetValue(e.IfcGuid, out var ids)) seen[e.IfcGuid] = ids = new List<long>();
                    ids.Add(e.Id);
                }
            }
            var dups = seen.Where(kv => kv.Value.Count > 1).OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            foreach (var kv in dups)
                res.Rows.Add(new CheckRow(CheckStatus.Fail, new[] { "Same IfcGUID on several elements (usually copy-paste)", kv.Key, Py.I(kv.Value.Count) }, kv.Value));
            var tseen = new Dictionary<string, List<long>>(StringComparer.Ordinal);
            foreach (var (id, g) in m.TypeGuids)
            {
                if (!tseen.TryGetValue(g, out var ids)) tseen[g] = ids = new List<long>();
                ids.Add(id);
            }
            var tdups = tseen.Where(kv => kv.Value.Count > 1).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            foreach (var kv in tdups)
                res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "Same Type IfcGUID on several types", kv.Key, Py.I(kv.Value.Count) }, kv.Value));
            if (missing.Count > 0)
                res.Rows.Add(new CheckRow(CheckStatus.Warn, new[] { "No stored IfcGUID yet (generated at export)", "-", Py.I(missing.Count) }, missing));
            int nDup = dups.Sum(kv => kv.Value.Count);
            if (nDup > 0) res.Escalate(CheckStatus.Fail);
            else if (tdups.Count > 0 || missing.Count > 0) res.Escalate(CheckStatus.Warn);
            res.Counts["duplicates"] = nDup;
            res.Counts["missing"] = missing.Count;
            res.Headline = $"{nDup} elements share an IfcGUID; {missing.Count} have none stored.";
            res.Notes.Add("Tick \"Store the IFC GUID in an element parameter after export\" in the export setup so BCF issues and Radar records keep pointing at the same elements.");
            return res;
        }

        // ── Will it export? (checks.export_check) ───────────────────────────────
        public static CheckResult Export(ModelFacts m, CxMapping cfg)
        {
            var res = new CheckResult("export", "Will it export?");
            res.Columns.AddRange(new[] { "Status", "Reason", "Category", "CX relevant", "Count", "Elements" });
            if (m.ExportViewName == null)
            {
                // RSP exports from a 3D view named "IFC"; without it nothing below can be judged.
                string want = ModelFacts.RequiredExportView;
                res.Escalate(CheckStatus.Fail);
                res.Rows.Add(new CheckRow(CheckStatus.Fail, new[] { $"No 3D view named \"{want}\"", "-", "-", "-" }, new List<long>()));
                foreach (string name in m.ExportViewCandidates)
                    res.Rows.Add(new CheckRow(CheckStatus.Info, new[] { "Possible export view, not named \"" + want + "\"", name, "-", "-" }, new List<long>()));
                res.Headline = $"No 3D view named \"{want}\": create one (or rename the export view) so this check can see what will export.";
                res.Notes.Add($"The export check only uses a 3D view named exactly \"{want}\", the view the RSP export setup exports from.");
                return res;
            }
            var groups = new Dictionary<(string, string, string), List<long>>();
            int total = 0, cxTotal = 0;
            foreach (ElementRecord e in m.Elements)
            {
                if (SpatialCategories.Contains(e.Info.Category)) continue;
                total++;
                bool cx = cfg.Entities.Contains(e.Info.Entity);
                if (cx) cxTotal++;
                string reason;
                if (e.Info.Excluded) reason = "Set not to export (Export to IFC = No, or DontExport)";
                else if (e.VisibleInExportView == false) reason = e.HiddenReason ?? "Cut by section box or crop, or removed by a view filter";
                else continue;
                var k = (reason, e.CategoryName, cx ? "Yes" : "No");
                if (!groups.TryGetValue(k, out var ids)) groups[k] = ids = new List<long>();
                ids.Add(e.Id);
            }
            int missingCx = 0;
            foreach (var kv in groups.OrderBy(kv => kv.Key.Item3 != "Yes").ThenByDescending(kv => kv.Value.Count)
                         .ThenBy(kv => kv.Key.Item1 + "|" + kv.Key.Item2, StringComparer.Ordinal))
            {
                bool yes = kv.Key.Item3 == "Yes";
                CheckStatus s = yes ? CheckStatus.Warn : CheckStatus.Info;
                if (yes) missingCx += kv.Value.Count;
                res.Rows.Add(new CheckRow(s, new[] { kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, Py.I(kv.Value.Count) }, kv.Value));
                res.Escalate(s);
            }
            int other = groups.Where(kv => kv.Key.Item3 == "No").Sum(kv => kv.Value.Count);
            res.Counts["missing_cx"] = missingCx;
            res.Counts["total"] = total;
            res.Counts["cx_total"] = cxTotal;
            res.Headline = $"Export view \"{m.ExportViewName}\": {missingCx} of {cxTotal} CX elements will not export, {other} other elements left out.";
            res.Notes.Add("Assumes the export setup uses \"Export only elements visible in view\". Rooms and areas are not judged by view visibility; check \"Export rooms in 3D views\" in the setup.");
            if (m.LinkInstances > 0) res.Notes.Add($"{m.LinkInstances} linked models are not exported unless the setup exports links.");
            return res;
        }

        // ── IFC export settings vs the RSP standard (ifcexport.check) ───────────
        private static readonly HashSet<string> IgnoreSettings = new HashSet<string>(StringComparer.Ordinal)
            { "Name", "ActiveViewId", "ActivePhaseId", "IsBuiltIn", "IsInSession", "IsDefaultSettings" };

        /// <summary>
        /// Differences between the RSP standard and one setup. Two deliberate fixes over pyRevit:
        /// a setting the standard leaves null matches a setup that leaves it null too, and nested
        /// settings (ProjectAddress, ClassificationSettings) are compared field by field rather than
        /// as Python repr text, which never matched.
        /// </summary>
        public static List<(string Key, string Want, string Have)> CompareSettings(IDictionary<string, object?> standard, IDictionary<string, object?> setup)
        {
            var diffs = new List<(string, string, string)>();
            foreach (string k in standard.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (IgnoreSettings.Contains(k) || k.StartsWith("_", StringComparison.Ordinal)) continue;
                object? want = standard[k];
                bool present = setup.TryGetValue(k, out object? have);
                if (want == null && (!present || have == null || (have is string hs && (hs.Length == 0 || hs == "null")))) continue;
                if (!present || have == null) diffs.Add((k, Show(want), "(not set)"));
                else if (Norm(Nested(have)) != Norm(want)) diffs.Add((k, Show(want), Show(have)));
            }
            return diffs;
        }

        /// <summary>A nested setting stored as a JSON string is compared as the object it holds.</summary>
        private static object? Nested(object? v)
        {
            if (v is string s && s.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                try { return Json.MiniJson.Parse(s); } catch (FormatException) { }
            }
            return v;
        }

        private static string Norm(object? v) => v switch
        {
            null => "none",
            bool b => b ? "true" : "false",
            double d => (d == Math.Floor(d) && Math.Abs(d) < 1e15 ? d.ToString("0", CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture)),
            IDictionary<string, object?> o => "{" + string.Join(",", o.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key.ToLowerInvariant() + ":" + Norm(Nested(kv.Value)))) + "}",
            _ => (Convert.ToString(v, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant(),
        };

        private static string Show(object? v) => v switch
        {
            null => "None",
            bool b => b ? "True" : "False",
            string s => s,
            _ => Json.MiniJson.Write(v),
        };

        /// <summary>
        /// File path settings (the property set file, the parameter mapping table). K-53: they are
        /// compared on their own and never reset, until Q-4 decides how the property set file is deployed.
        /// </summary>
        public static bool IsPathSetting(string key) => key.EndsWith("FileName", StringComparison.Ordinal);

        /// <summary>The setup closest to the standard and its differences, split into settings and file paths.</summary>
        public static (string? Setup, List<(string Key, string Want, string Have)> Settings, List<(string Key, string Want, string Have)> Paths)
            ClosestSetup(ModelFacts m, IDictionary<string, object?> standard)
        {
            string? best = null;
            List<(string, string, string)>? bestSettings = null, bestPaths = null;
            foreach (var kv in m.ExportSetups.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var d = CompareSettings(standard, kv.Value);
                var s = d.Where(x => !IsPathSetting(x.Key)).ToList();
                if (bestSettings == null || s.Count < bestSettings.Count)
                {
                    best = kv.Key;
                    bestSettings = s;
                    bestPaths = d.Where(x => IsPathSetting(x.Key)).ToList();
                }
            }
            return (best, bestSettings ?? new List<(string, string, string)>(), bestPaths ?? new List<(string, string, string)>());
        }

        /// <summary>
        /// A setup reset to the RSP standard (A-02, K-53): every compared setting takes the standard's
        /// value, except file paths, the setup's own name and Revit's ids. Returns the new settings and
        /// the keys that changed.
        /// </summary>
        public static (Dictionary<string, object?> Settings, List<string> Changed) ResetToStandard(
            IDictionary<string, object?> standard, IDictionary<string, object?> setup)
        {
            var output = new Dictionary<string, object?>(setup, StringComparer.Ordinal);
            var changed = new List<string>();
            foreach (var (key, _, _) in CompareSettings(standard, setup))
            {
                if (IsPathSetting(key)) continue;
                output[key] = standard[key];
                changed.Add(key);
            }
            return (output, changed);
        }

        public static CheckResult ExportSettings(ModelFacts m, IDictionary<string, object?>? standard)
        {
            var res = new CheckResult("export_settings", "IFC export settings");
            res.Columns.AddRange(new[] { "Status", "Setup", "Setting", "RSP standard", "This model" });
            if (m.ExportSetups.Count == 0)
            {
                res.Escalate(CheckStatus.Warn);
                res.Headline = "No saved IFC export setups found in this model.";
                if (m.UnreadableExportSchemas.Count > 0)
                    res.Notes.Add("These IFC storage schemas exist but are locked to the exporter add-in: " + string.Join(", ", m.UnreadableExportSchemas));
                res.Notes.Add("Load the RSP setup in the IFC export dialog and save it in the model.");
                return res;
            }
            if (standard == null)
            {
                res.Escalate(CheckStatus.Warn);
                res.Headline = $"Found {m.ExportSetups.Count} saved setups, but no RSP standard is defined yet. Use \"Save as RSP standard\" on a correctly configured setup.";
                foreach (var kv in m.ExportSetups.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                    res.Rows.Add(new CheckRow(CheckStatus.Info, new[] { kv.Key, $"{kv.Value.Count} settings", "-", "-" }));
                return res;
            }
            string? best = null;
            List<(string, string, string)>? bestDiffs = null;
            foreach (var kv in m.ExportSetups.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var d = CompareSettings(standard, kv.Value);
                if (bestDiffs == null || d.Count < bestDiffs.Count) { best = kv.Key; bestDiffs = d; }
            }
            if (bestDiffs!.Count == 0)
            {
                res.Headline = $"Setup \"{best}\" matches the RSP standard.";
                res.Rows.Add(new CheckRow(CheckStatus.Pass, new[] { best!, "all settings", "match", "match" }));
            }
            else
            {
                res.Escalate(CheckStatus.Fail);
                res.Headline = $"Closest setup \"{best}\" differs from the RSP standard in {bestDiffs.Count} settings.";
                foreach (var (k, want, have) in bestDiffs)
                    res.Rows.Add(new CheckRow(CheckStatus.Fail, new[] { best!, k, want, have }));
            }
            var others = m.ExportSetups.Keys.Where(n => n != best).OrderBy(n => n, StringComparer.Ordinal).ToList();
            if (others.Count > 0)
                res.Notes.Add("Other saved setups: " + string.Join(", ", others) + $". Make sure the team exports with \"{best}\".");
            res.Counts["setups"] = m.ExportSetups.Count;
            res.Counts["differences"] = bestDiffs.Count;
            return res;
        }
    }
}
