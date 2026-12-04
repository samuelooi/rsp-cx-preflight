using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Rules;

namespace CxPreflight.Core.Checks
{
    /// <summary>
    /// What the action on a step does (K-51). Only fixes the knowledge base agrees are automatic;
    /// the rest are guided: show the elements, open the right Revit dialog, or a link.
    /// </summary>
    public enum FixKind
    {
        None,
        /// <summary>A-01, A-07: load missing parameters, extend partial bindings, vary by group.</summary>
        RepairParameters,
        /// <summary>A-03: create the 3D view "IFC".</summary>
        CreateExportView,
        /// <summary>A-08: CX categories on, phase, hidden worksets. Never the section box.</summary>
        FixExportView,
        /// <summary>A-02 with K-53: every setting but the file paths.</summary>
        ResetExportSettings,
        /// <summary>A-09: rename the levels the user confirms (the level only).</summary>
        RenameLevels,
        /// <summary>A-11: new IfcGUIDs on the copies, the original keeps its own.</summary>
        RepairGuids,
        /// <summary>Guided: Revit's Location dialog.</summary>
        OpenLocation,
        /// <summary>Guided: Revit's IFC export dialog, to load and save the RSP setup.</summary>
        OpenIfcExport,
        /// <summary>Guided, A-12: a download page.</summary>
        OpenLink,
        /// <summary>Guided: the Parameters tab's pick-and-fill (A-04) and Inspect.</summary>
        OpenFill,
        /// <summary>K-47: write the project's optional list into the model.</summary>
        SyncOptional,
        /// <summary>Guided: select and zoom to the elements.</summary>
        ShowElements,
    }

    /// <summary>One item of a stage, or one warning.</summary>
    public sealed class StageItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>Fail blocks its stage; Warn never blocks; Info = not checked or nothing to judge.</summary>
        public CheckStatus Status { get; set; } = CheckStatus.Pass;
        /// <summary>One short line for the panel.</summary>
        public string Detail { get; set; } = "";
        /// <summary>The longer explanation, shown as a tooltip and in confirmations.</summary>
        public string More { get; set; } = "";
        /// <summary>The knowledge-base ruling behind the item, e.g. "K-13". Internal: never shown in the panel (K-55).</summary>
        public string Ruling { get; set; } = "";
        public FixKind Fix { get; set; }
        public string FixLabel { get; set; } = "";
        public string? Url { get; set; }
        public IReadOnlyList<long> Ids { get; set; } = Array.Empty<long>();
        /// <summary>What the fix needs: the setup name, or level id → new name.</summary>
        public Dictionary<string, string> Data { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>How each Data entry reads in the panel, e.g. "L1 → 1st Storey".</summary>
        public Dictionary<string, string> Labels { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The elements behind the item by category, then family type (classification).</summary>
        public List<BreakdownGroup> Breakdown { get; } = new List<BreakdownGroup>();

        public bool HasFix => Fix != FixKind.None;
        /// <summary>True when the action only guides (K-51) rather than changing the model.</summary>
        public bool Guided => Fix == FixKind.OpenLocation || Fix == FixKind.OpenIfcExport || Fix == FixKind.OpenLink
                              || Fix == FixKind.OpenFill || Fix == FixKind.ShowElements;
    }

    /// <summary>One category in a breakdown, with its family types.</summary>
    public sealed class BreakdownGroup
    {
        public string Name { get; set; } = "";
        public List<BreakdownRow> Rows { get; } = new List<BreakdownRow>();
        public int Count => Rows.Sum(r => r.Ids.Count);
    }

    /// <summary>One family type: what's wrong, and its elements.</summary>
    public sealed class BreakdownRow
    {
        public string Label { get; set; } = "";
        public string Note { get; set; } = "";
        public List<long> Ids { get; } = new List<long>();
    }

    public sealed class Stage
    {
        public Stage(string id, string name, IReadOnlyList<StageItem> items)
        {
            Id = id;
            Name = name;
            Items = items;
        }

        public string Id { get; }
        public string Name { get; }
        public IReadOnlyList<StageItem> Items { get; }
        public bool Done => Items.All(i => i.Status != CheckStatus.Fail);
        public int Open => Items.Count(i => i.Status == CheckStatus.Fail);
    }

    /// <summary>
    /// The fill bar (K-50). Total = values the elements in the export view need; complete = filled +
    /// blanks accepted by a condition rule (none until the cxproject file holds rules, P3); missing =
    /// the rest. Optional parameters (K-46) aren't counted; there are none until P3 either.
    /// </summary>
    public sealed class FillBar
    {
        public int Elements { get; set; }
        public int Total { get; set; }
        public int Filled { get; set; }
        public int Accepted { get; set; }
        public int Missing => Math.Max(0, Total - Filled - Accepted);
        public bool Done => Missing == 0;
        /// <summary>Parameter → missing values, most first.</summary>
        public List<(string Name, int Count)> MostMissed { get; } = new List<(string, int)>();
        /// <summary>Elements with at least one missing value.</summary>
        public List<long> GapIds { get; } = new List<long>();
        /// <summary>K-49: blank rule id → blanks it accepted (each rule shows its count).</summary>
        public Dictionary<string, int> ByRule { get; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>K-46, K-50: optional parameters left out of the total, shown as a note beside the bar.</summary>
        public List<string> Optional { get; } = new List<string>();

        public double Share(int part) => Total > 0 ? (double)part / Total : 0;

        public string Describe() => Total == 0
            ? "No element in the export view needs CX values."
            : string.Format(CultureInfo.InvariantCulture, "{0:N0} of {1:N0} values filled · {2:N0} missing", Filled, Total, Missing);
    }

    /// <summary>One weighted part of the readiness score (K-63).</summary>
    public sealed class ScorePart
    {
        public ScorePart(string name, double weight, double ratio)
        {
            Name = name;
            Weight = weight;
            Ratio = double.IsNaN(ratio) ? 0 : Math.Max(0, Math.Min(1, ratio));
        }

        public string Name { get; }
        public double Weight { get; }
        public double Ratio { get; }
        public double Earned => Weight * Ratio;
    }

    /// <summary>The header (K-52): three stages, the fill bar, and warnings that never block.</summary>
    public sealed class StageReport
    {
        public IReadOnlyList<Stage> Stages { get; set; } = Array.Empty<Stage>();
        public IReadOnlyList<StageItem> Warnings { get; set; } = Array.Empty<StageItem>();
        public FillBar Fill { get; set; } = new FillBar();
        /// <summary>K-63: the weighted readiness score; READY still comes from the stages.</summary>
        public IReadOnlyList<ScorePart> Score { get; set; } = Array.Empty<ScorePart>();
        public int Percent
        {
            get
            {
                int p = (int)Math.Round(Score.Sum(s => s.Earned), MidpointRounding.AwayFromZero);
                return IsReady ? p : Math.Min(p, 99);   // 100% only when READY
            }
        }

        public bool IsReady => Stages.Count > 0 && Stages.All(s => s.Done);
        /// <summary>The first stage not done (K-10: one stage at a time); null when ready.</summary>
        public Stage? Current => Stages.FirstOrDefault(s => !s.Done);
        /// <summary>The Next step: the first open item of the current stage.</summary>
        public StageItem? Next => Current?.Items.FirstOrDefault(i => i.Status == CheckStatus.Fail);
        public string Verdict => IsReady ? "READY" : Current == null ? "NOT CHECKED" : "STAGE " + (Stages.ToList().IndexOf(Current) + 1) + " OF " + Stages.Count;
    }

    /// <summary>
    /// Builds the stages from the check results. Nothing here changes the model. Panel text is
    /// one short line per item (K-55); the explanation goes in <see cref="StageItem.More"/>.
    /// </summary>
    public static class StageBuilder
    {
        public const string ModelStage = "model";
        public const string ClassStage = "classification";
        public const string FillStage = "filling";

        public static StageReport Build(ModelFacts m, Requirements req, ParameterAuditResult? audit,
            IReadOnlyDictionary<string, CheckResult> results, IDictionary<string, object?>? standard, VersionRules? versions,
            Project.ProjectPolicy? policy = null)
        {
            var warnings = new List<StageItem>();
            CheckResult levels = results["levels"], export = results["export"], mapping = results["mapping"];
            CheckResult guid = results["guid"], rooms = results["rooms"];

            var model = new List<StageItem>
            {
                Versions(m, versions),
                Parameters(audit, m, warnings),
                Geolocation(levels),
                ExportView(m, export, warnings),
                ExportSettings(m, standard, warnings),
            };

            var exported = new HashSet<long>(Exported(m).Select(e => e.Id));
            var wrong = PreflightChecks.Misclassified(mapping).Where(exported.Contains).OrderBy(i => i).ToList();
            var classItem = new StageItem
            {
                Id = "classification", Name = "IFC class and subtype", Ruling = "K-23",
                Status = wrong.Count > 0 ? CheckStatus.Fail : CheckStatus.Pass,
                More = "Every exported element needs its IFC class and CX subtype. Open a category, select a type, and set its class in Properties.",
                Fix = wrong.Count > 0 ? FixKind.ShowElements : FixKind.None, FixLabel = "Select all", Ids = wrong,
            };
            ClassBreakdown(mapping, exported, classItem.Breakdown);
            classItem.Detail = wrong.Count == 0 ? "All correct"
                : $"{wrong.Count:N0} elements · {classItem.Breakdown.Sum(g => g.Rows.Count):N0} types · {classItem.Breakdown.Count:N0} categories";
            var classification = new List<StageItem> { classItem };

            policy ??= Project.ProjectPolicy.None;
            FillBar fill = Fill(m, req, policy);
            var filling = new List<StageItem>
            {
                new StageItem
                {
                    Id = "values", Name = "CX values", Ruling = "K-50",
                    Status = fill.Done ? CheckStatus.Pass : CheckStatus.Fail,
                    Detail = fill.Total == 0 ? "None needed" : fill.Done ? "All filled" : $"{fill.Missing:N0} missing on {fill.GapIds.Count:N0} elements",
                    More = fill.Describe() + (fill.MostMissed.Count > 0
                        ? ". Most missed: " + string.Join(", ", fill.MostMissed.Take(5).Select(x => $"{x.Name} ({x.Count:N0})")) + "."
                        : ".")
                        + (fill.Optional.Count > 0 ? "\nOptional in this project: " + string.Join(", ", fill.Optional) + "." : "")
                        + string.Concat(policy.BlankRules.Where(r => fill.ByRule.ContainsKey(r.Id)).Select(r => $"\n{r.Describe()}: {fill.ByRule[r.Id]:N0} accepted")),
                    Fix = fill.Done ? FixKind.None : FixKind.OpenFill, FixLabel = "Fill", Ids = fill.GapIds,
                },
            };

            // Wrong-format values (the old Compliance › Values check): a wrong value fails CX, so it blocks Filling.
            CheckResult values = results["values"];
            var badRows = values.Rows.Select(r => (Cells: r.Cells, Ids: r.Ids.Where(exported.Contains).ToList())).Where(r => r.Ids.Count > 0).ToList();
            int badValues = badRows.Sum(r => r.Ids.Count);
            filling.Add(new StageItem
            {
                Id = "values_valid", Name = "Values in the right format", Ruling = "K-63",
                Status = badValues > 0 ? CheckStatus.Fail : CheckStatus.Pass,
                Detail = badValues > 0 ? $"{badValues:N0} wrong on {badRows.SelectMany(r => r.Ids).Distinct().Count():N0} elements" : "All valid",
                More = string.Join("\n", badRows.Take(8).Select(r => $"{r.Cells[0]}: \"{r.Cells[1]}\" → {r.Cells[2]} ({r.Ids.Count:N0})")),
                Fix = badValues > 0 ? FixKind.ShowElements : FixKind.None, FixLabel = "Select",
                Ids = badRows.SelectMany(r => r.Ids).Distinct().OrderBy(i => i).ToList(),
            });

            Storeys(m, levels, warnings);
            Guids(guid, warnings);
            Rooms(rooms, warnings);
            InPlace(mapping, exported, warnings);
            if (policy.OptionalOutOfSync)
                warnings.Add(new StageItem
                {
                    Id = "optional_sync", Name = "Optional parameters differ from the project", Ruling = "K-47", Status = CheckStatus.Warn,
                    Detail = policy.Optional.Count == 0 ? "The project has none; the model has a list" : $"The project has {policy.Optional.Count} optional",
                    More = "The project file holds the master list. Update copies it into this model (one Undo).",
                    Fix = FixKind.SyncOptional, FixLabel = "Update", Data = { ["optional"] = policy.ProjectOptionalKey },
                });

            // K-63 (interpretation of decision 6): Setup 10, Classification 10, Data 50, Spaces 20, Values valid 10.
            int exportedCount = exported.Count;
            var (validSpaces, spaces) = PreflightChecks.ValidSpaces(m, rooms);
            var score = new List<ScorePart>
            {
                new ScorePart("Setup", 10, model.Count == 0 ? 1 : (double)model.Count(i => i.Status != CheckStatus.Fail) / model.Count),
                new ScorePart("Classification", 10, exportedCount == 0 ? 1 : 1 - (double)wrong.Count / exportedCount),
                new ScorePart("Values filled", 50, fill.Total == 0 ? 1 : (double)fill.Filled / fill.Total),
                new ScorePart("Rooms and areas", 20, spaces == 0 ? 1 : (double)validSpaces / spaces),
                new ScorePart("Values valid", 10, fill.Filled == 0 ? 1 : 1 - Math.Min(1, (double)badValues / fill.Filled)),
            };

            return new StageReport
            {
                Stages = new[]
                {
                    new Stage(ModelStage, "Ready to model", model),
                    new Stage(ClassStage, "Classification", classification),
                    new Stage(FillStage, "Filling", filling),
                },
                Warnings = warnings,
                Fill = fill,
                Score = score,
            };
        }

        /// <summary>K-23 rows by category, then family type, most elements first; only elements the IFC will carry.</summary>
        private static void ClassBreakdown(CheckResult mapping, HashSet<long> exported, List<BreakdownGroup> output)
        {
            // Mapping rows: issue, category, family : type, exports as, count.
            var rows = mapping.Rows
                .Where(r => r.Status == CheckStatus.Fail || r.Cells[0].StartsWith("No CX subtype", StringComparison.Ordinal))
                .Select(r => (Cells: r.Cells, Ids: r.Ids.Where(exported.Contains).ToList()))
                .Where(r => r.Ids.Count > 0);
            foreach (var cat in rows.GroupBy(r => r.Cells[1], StringComparer.Ordinal))
            {
                var g = new BreakdownGroup { Name = cat.Key };
                foreach (var type in cat.GroupBy(r => r.Cells[2], StringComparer.Ordinal))
                {
                    var row = new BreakdownRow { Label = type.Key };
                    row.Note = string.Join(" · ", type.Select(r => ClassNote(r.Cells[0], r.Cells[3])).Distinct());
                    foreach (var r in type) row.Ids.AddRange(r.Ids);
                    g.Rows.Add(row);
                }
                g.Rows.Sort((a, b) => b.Ids.Count != a.Ids.Count ? b.Ids.Count.CompareTo(a.Ids.Count) : string.CompareOrdinal(a.Label, b.Label));
                output.Add(g);
            }
            output.Sort((a, b) => b.Count != a.Count ? b.Count.CompareTo(a.Count) : string.CompareOrdinal(a.Name, b.Name));
        }

        /// <summary>The mapping issue in a few words: what it exports as, and what's missing.</summary>
        private static string ClassNote(string issue, string exportsAs)
        {
            if (issue.StartsWith("Exports as IfcBuildingElementProxy", StringComparison.Ordinal)) return "Proxy: set the IFC class";
            if (issue.StartsWith("Subtype \"", StringComparison.Ordinal))
            {
                int end = issue.IndexOf('"', 9);
                return $"{exportsAs}: subtype \"{(end > 9 ? issue.Substring(9, end - 9) : "?")}\" not valid";
            }
            if (issue.StartsWith("No CX subtype", StringComparison.Ordinal)) return exportsAs + ": no subtype";
            return issue;
        }

        /// <summary>Elements the IFC will carry: exported, and not left out of the export view.</summary>
        public static IEnumerable<ElementRecord> Exported(ModelFacts m) =>
            m.Elements.Where(e => !e.Info.Excluded && e.Info.Entity.Length > 0 && e.VisibleInExportView != false);

        /// <summary>
        /// K-50, from the facts: total leaves out the optional parameters (K-46); a blank a rule
        /// accepts (K-49) counts as complete. Per-element "not required" marks don't count (K-54).
        /// </summary>
        public static FillBar Fill(ModelFacts m, Requirements req, Project.ProjectPolicy? policy = null)
        {
            policy ??= Project.ProjectPolicy.None;
            var bar = new FillBar();
            var missed = new Dictionary<string, int>(StringComparer.Ordinal);
            var optionalSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ElementRecord e in Exported(m))
            {
                IfcInfo info = e.Info;
                if (!req.Mapping.Entities.Contains(info.Entity) || string.IsNullOrEmpty(info.Subtype)) continue;
                IReadOnlyList<CxParam> reqs = req.Required(info.Entity, info.Subtype);
                if (reqs.Count == 0) continue;
                bar.Elements++;
                bool gap = false;
                foreach (CxParam p in reqs)
                {
                    if (policy.Optional.Contains(p.PropertyName)) { optionalSeen.Add(p.PropertyName); continue; }
                    bar.Total++;
                    if (e.Values.TryGetValue(p.PropertyName, out ParamValue? v) && v.State == "filled") bar.Filled++;
                    else if (policy.BlankRules.Count > 0 && Project.BlankRules.Accepting(policy.BlankRules, e, p.PropertyName) is Project.BlankRule rule)
                    {
                        bar.Accepted++;
                        bar.ByRule[rule.Id] = bar.ByRule.TryGetValue(rule.Id, out int k) ? k + 1 : 1;
                    }
                    else
                    {
                        gap = true;
                        missed[p.PropertyName] = missed.TryGetValue(p.PropertyName, out int n) ? n + 1 : 1;
                    }
                }
                if (gap) bar.GapIds.Add(e.Id);
            }
            bar.MostMissed.AddRange(missed.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)));
            bar.Optional.AddRange(optionalSeen.OrderBy(n => n, StringComparer.Ordinal));
            return bar;
        }

        // ── Stage 1: ready to model (K-13) ───────────────────────────────────────

        private static StageItem Versions(ModelFacts m, VersionRules? rules)
        {
            var item = new StageItem { Id = "versions", Name = "Revit and IFC exporter", Ruling = "K-15, K-16" };
            if (m.RevitVersion.Length == 0)
            {
                item.Status = CheckStatus.Info;
                item.Detail = "Not checked";
                return item;
            }
            string? exMin = rules?.ExporterMin(m.RevitVersion);
            string? buildMin = rules?.RevitBuildMin(m.RevitVersion);
            item.More = $"Revit {m.RevitVersion}" + (m.RevitBuild.Length > 0 ? $" ({m.RevitBuild})" : "")
                        + (buildMin != null ? $", minimum build {buildMin}" : "")
                        + $". IFC exporter {m.ExporterVersion ?? "not found"}" + (exMin != null ? $", minimum {exMin}" : ", no minimum set") + ".";

            if (buildMin != null && m.RevitBuild.Length > 0 && VersionRules.Compare(m.RevitBuild, buildMin) < 0)
            {
                item.Status = CheckStatus.Fail;
                item.Detail = $"Update Revit (needs {buildMin})";
                item.Fix = FixKind.OpenLink;
                item.FixLabel = "Get update";
                item.Url = rules!.RevitDownload;
            }
            else if (m.ExporterVersion != null && exMin != null && VersionRules.Compare(m.ExporterVersion, exMin) < 0)
            {
                item.Status = CheckStatus.Fail;
                item.Detail = $"Exporter {m.ExporterVersion}: update to {exMin}";
                item.Fix = FixKind.OpenLink;
                item.FixLabel = "Get exporter";
                item.Url = rules!.ExporterDownload;
            }
            else if (m.ExporterVersion == null)
            {
                item.Status = CheckStatus.Warn;
                item.Detail = "Exporter version not found";
            }
            else item.Detail = $"Revit {m.RevitVersion} · exporter {m.ExporterVersion}";
            return item;
        }

        private static StageItem Parameters(ParameterAuditResult? audit, ModelFacts m, List<StageItem> warnings)
        {
            var item = new StageItem { Id = "parameters", Name = "CX parameters", Ruling = "K-13, A-01, A-07" };
            InjectionPlan? plan = audit?.Injection;
            if (audit == null)
            {
                item.Status = CheckStatus.Info;
                item.Detail = "Not checked";
                return item;
            }
            bool ok = audit.Complete >= audit.Total;
            item.Status = ok ? CheckStatus.Pass : CheckStatus.Fail;
            item.Detail = ok ? $"All {audit.Total} loaded"
                : string.Join(" · ", new[] { audit.Missing > 0 ? $"{audit.Missing} missing" : "", audit.Partial > 0 ? $"{audit.Partial} missing categories" : "" }.Where(s => s.Length > 0));
            item.More = $"{audit.Complete} of {audit.Total} CX parameters are loaded and bound to every category that needs them."
                        + (plan != null && plan.NoDefinition.Count > 0 ? " Not in the SPT file, add by hand: " + string.Join(", ", plan.NoDefinition) + "." : "");
            if (!ok && plan != null && plan.Blocked != null)
                item.Detail += " · " + plan.Blocked;
            else if (!ok && plan != null && plan.Items.Count > 0)
            {
                item.Fix = FixKind.RepairParameters;
                item.FixLabel = "Add parameters";
            }

            if (m.NotVaryingByGroup.Count > 0)
                warnings.Add(new StageItem
                {
                    Id = "vary_by_group", Name = "Parameters not varying by group", Ruling = "K-22, A-07", Status = CheckStatus.Warn,
                    Detail = $"{m.NotVaryingByGroup.Count} parameters",
                    More = "Grouped copies can't hold their own values until these vary by group instance. Switching keeps every value: "
                           + string.Join(", ", m.NotVaryingByGroup) + ".",
                    Fix = plan?.Blocked == null ? FixKind.RepairParameters : FixKind.None, FixLabel = "Fix",
                });
            return item;
        }

        private static StageItem Geolocation(CheckResult levels)
        {
            CheckRow? bp = levels.Rows.FirstOrDefault(r => r.Cells.Count > 1 && r.Cells[0] == "Project base point");
            bool ok = PreflightChecks.CoordinatesOk(levels);
            return new StageItem
            {
                Id = "geolocation", Name = "Geolocation", Ruling = "K-13, A-10",
                Status = ok ? CheckStatus.Pass : CheckStatus.Fail,
                Detail = ok ? "In SVY21" : "Not in SVY21",
                More = bp?.Cells[1] ?? "The project base point couldn't be read.",
                Fix = ok ? FixKind.None : FixKind.OpenLocation, FixLabel = "Open Location",
            };
        }

        /// <summary>Hidden reasons A-08 fixes: CX categories, worksets, the phase. Not elements hidden one by one, filters or the section box.</summary>
        public static bool FixableReason(string reason) =>
            reason == "Category hidden in the export view" || reason == "Workset hidden in the export view"
            || reason == "Workset hidden by default" || reason.StartsWith("Created in a later phase", StringComparison.Ordinal)
            || reason.StartsWith("Demolished in the export view phase", StringComparison.Ordinal);

        /// <summary>Left out on purpose sometimes: a section box splits large exports (A-08); design options.</summary>
        private static bool DeliberateReason(string reason) =>
            reason.StartsWith("Cut by section box", StringComparison.Ordinal) || reason == "In a non-primary design option";

        private static StageItem ExportView(ModelFacts m, CheckResult export, List<StageItem> warnings)
        {
            var item = new StageItem { Id = "export_view", Name = "IFC view", Ruling = "K-13, K-39, A-03, A-08" };
            if (m.ExportViewName == null)
            {
                item.Status = CheckStatus.Fail;
                item.Detail = $"No 3D view named \"{ModelFacts.RequiredExportView}\"";
                item.More = m.ExportViewCandidates.Count > 0 ? "Views that look meant for export: " + string.Join(", ", m.ExportViewCandidates) + "." : "";
                item.Fix = FixKind.CreateExportView;
                item.FixLabel = "Create view";
                return item;
            }
            // Rows: reason, category, CX relevant, count.
            var cx = export.Rows.Where(r => r.Cells.Count > 2 && r.Cells[2] == "Yes" && !r.Cells[0].StartsWith("Set not to export", StringComparison.Ordinal)).ToList();
            var blocking = cx.Where(r => !DeliberateReason(r.Cells[0])).ToList();
            var deliberate = cx.Where(r => DeliberateReason(r.Cells[0])).ToList();
            int n = blocking.Sum(r => r.Ids.Count);
            item.Status = n > 0 ? CheckStatus.Fail : CheckStatus.Pass;
            item.Ids = blocking.SelectMany(r => r.Ids).ToList();
            if (n == 0) item.Detail = "All CX elements show";
            else
            {
                item.Detail = $"{n:N0} CX elements hidden";
                item.More = string.Join("\n", blocking.GroupBy(r => r.Cells[0])
                    .Select(g => $"{g.Key}: {g.Sum(r => r.Ids.Count):N0} ({string.Join(", ", g.Select(r => r.Cells[1]).Distinct())})"));
                if (blocking.Any(r => FixableReason(r.Cells[0])))
                {
                    item.Fix = FixKind.FixExportView;
                    item.FixLabel = "Fix view";
                    if (blocking.Any(r => !FixableReason(r.Cells[0])))
                        item.More += "\nElements hidden one by one stay hidden: unhide them in the view.";
                }
                else
                {
                    item.Fix = FixKind.ShowElements;
                    item.FixLabel = "Select";
                }
            }
            // Not blocking, but say which it is: the catch-all reason is split by HiddenDetail.
            var byId = m.Elements.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
            var left = deliberate.SelectMany(r => r.Ids.Select(id => (Id: id, Category: r.Cells[1], Reason: r.Cells[0])))
                .GroupBy(x => byId.TryGetValue(x.Id, out ElementRecord? e) && e.HiddenDetail != null ? e.HiddenDetail
                    : x.Reason == "In a non-primary design option" ? x.Reason : "Not drawn in 3D views");
            foreach (var g in left.OrderByDescending(g => g.Count()))
            {
                var (id, name, more) = LeftOut(g.Key);
                var cats = g.GroupBy(x => x.Category).OrderByDescending(c => c.Count()).Select(c => $"{c.Key} ({c.Count():N0})");
                warnings.Add(new StageItem
                {
                    Id = id, Name = name, Ruling = "A-08", Status = CheckStatus.Warn,
                    Detail = $"{g.Count():N0} CX elements won't export",
                    More = more + "\n" + string.Join(", ", cats),
                    Fix = FixKind.ShowElements, FixLabel = "Select", Ids = g.Select(x => x.Id).ToList(),
                });
            }
            return item;
        }

        private static (string Id, string Name, string More) LeftOut(string reason) => reason switch
        {
            "Outside the section box" => ("export_view_box", "Outside the IFC view's section box",
                "Fine when a large export is split in parts on purpose. Preflight never changes the section box."),
            "Removed by a view filter" => ("export_view_filter", "Hidden by a filter in the IFC view",
                "A view filter in the IFC view hides them. Turn the filter off if they should export."),
            "Outside the view's crop" => ("export_view_crop", "Outside the IFC view's crop",
                "The IFC view's crop region cuts them out."),
            "In a non-primary design option" => ("export_view_option", "In a secondary design option",
                "Only the primary design option exports."),
            _ => ("export_view_undrawn", "Not drawn in the IFC view",
                "Revit doesn't draw them in this 3D view (no 3D geometry, or hidden by a detail level or subcategory setting)."),
        };

        private static StageItem ExportSettings(ModelFacts m, IDictionary<string, object?>? standard, List<StageItem> warnings)
        {
            var item = new StageItem { Id = "export_settings", Name = "IFC export settings", Ruling = "K-13, K-17, A-02, K-53" };
            if (standard == null)
            {
                item.Status = CheckStatus.Warn;
                item.Detail = "No RSP standard to compare";
                return item;
            }
            if (m.ExportSetups.Count == 0)
            {
                item.Status = CheckStatus.Fail;
                item.Detail = "No saved setup";
                item.More = "Load the RSP setup in the IFC export dialog and save it in the model.";
                item.Fix = FixKind.OpenIfcExport;
                item.FixLabel = "Open IFC export";
                return item;
            }
            var (setup, settings, paths) = PreflightChecks.ClosestSetup(m, standard);
            item.Status = settings.Count > 0 ? CheckStatus.Fail : CheckStatus.Pass;
            item.Detail = settings.Count == 0 ? $"\"{setup}\" matches" : $"\"{setup}\": {settings.Count} settings differ";
            item.More = string.Join("\n", settings.Select(s => $"{s.Key}: {s.Have} → {s.Want}"));
            if (settings.Count > 0)
            {
                item.Fix = FixKind.ResetExportSettings;
                item.FixLabel = "Reset";
                item.Data["setup"] = setup!;
            }
            if (paths.Count > 0)
                warnings.Add(new StageItem
                {
                    Id = "pset_path", Name = "Property set file path", Ruling = "K-53, Q-4", Status = CheckStatus.Warn,
                    Detail = $"Set it in \"{setup}\" in the IFC export dialog",
                    More = string.Join("\n", paths.Select(p => $"This model: {p.Have}\nRSP standard: {p.Want}"))
                           + "\nOpen the IFC export dialog, edit the setup, pick the property set file, save the setup and close without exporting.",
                    Fix = FixKind.OpenIfcExport, FixLabel = "Open IFC export",
                    Data = { ["message"] = $"Edit \"{setup}\": set the property set file, save the setup, close without exporting." },
                });
            return item;
        }

        // ── Warnings ─────────────────────────────────────────────────────────────

        private static void InPlace(CheckResult mapping, HashSet<long> exported, List<StageItem> warnings)
        {
            var rows = mapping.Rows.Where(r => r.Cells[0].StartsWith("In-place family", StringComparison.Ordinal))
                .Select(r => (Label: r.Cells[2], Ids: r.Ids.Where(exported.Contains).ToList())).Where(r => r.Ids.Count > 0).ToList();
            if (rows.Count == 0) return;
            warnings.Add(new StageItem
            {
                Id = "in_place", Name = "In-place families", Ruling = "K-63", Status = CheckStatus.Warn,
                Detail = $"{rows.Sum(r => r.Ids.Count):N0} elements in {rows.Count:N0} families",
                More = "Hard to classify and fill the same way each time; a loadable family is better.\n" + string.Join("\n", rows.Take(8).Select(r => $"{r.Label} ({r.Ids.Count})")),
                Fix = FixKind.ShowElements, FixLabel = "Select", Ids = rows.SelectMany(r => r.Ids).ToList(),
            });
        }

        private static void Storeys(ModelFacts m, CheckResult levels, List<StageItem> warnings)
        {
            if (!m.Levels.Any(l => l.IsBuildingStory))
                warnings.Add(new StageItem
                {
                    Id = "storeys", Name = "No building storeys", Ruling = "K-14", Status = CheckStatus.Warn,
                    Detail = "Tick Building Story on the storey levels",
                    More = $"None of the {m.Levels.Count} levels is a Building Story, so the IFC would have no storeys.",
                });
            foreach (CheckRow r in levels.Rows.Where(r => r.Status == CheckStatus.Warn && r.Cells[0].StartsWith("Level ", StringComparison.Ordinal)))
                warnings.Add(new StageItem
                {
                    Id = "level_" + r.Cells[0], Name = r.Cells[0], Ruling = "K-14", Status = CheckStatus.Warn,
                    Detail = r.Cells[1].StartsWith("Not a building storey", StringComparison.Ordinal) ? $"Not a storey, hosts {r.Ids.Count:N0} elements" : r.Cells[1],
                    More = r.Cells[1] + ".",
                    Fix = r.Ids.Count > 0 ? FixKind.ShowElements : FixKind.None, FixLabel = "Select", Ids = r.Ids,
                });

            List<StoreyName> names = StoreyNames.Check(m.Levels);
            if (names.Count == 0) return;
            var item = new StageItem
            {
                Id = "storey_names", Name = "Storey names", Ruling = "K-20, A-09", Status = CheckStatus.Warn,
                Detail = $"{names.Count} not standard (like \"1st Storey_BLK6\")",
                More = string.Join("\n", names.Where(n => n.Suggested == null).Select(n => $"{n.Name}: {n.Reason}")),
            };
            foreach (StoreyName n in names.Where(n => n.Suggested != null))
            {
                item.Data[n.LevelId.ToString(CultureInfo.InvariantCulture)] = n.Suggested!;
                item.Labels[n.LevelId.ToString(CultureInfo.InvariantCulture)] = n.Name + " → " + n.Suggested;
            }
            if (item.Data.Count > 0)
            {
                item.Fix = FixKind.RenameLevels;
                item.FixLabel = "Rename ticked";
            }
            warnings.Add(item);
        }

        private static void Guids(CheckResult guid, List<StageItem> warnings)
        {
            var dup = guid.Rows.Where(r => r.Status == CheckStatus.Fail).ToList();
            if (dup.Count == 0) return;
            int n = dup.Sum(r => r.Ids.Count);
            warnings.Add(new StageItem
            {
                Id = "duplicate_guids", Name = "Duplicate IfcGUIDs", Ruling = "A-11", Status = CheckStatus.Warn,
                Detail = $"{n:N0} elements share {dup.Count} GUIDs",
                More = "Usually from copy-paste. The original keeps its GUID; the copies get their own.",
                Fix = FixKind.RepairGuids, FixLabel = "Repair", Ids = dup.SelectMany(r => r.Ids).ToList(),
            });
        }

        private static void Rooms(CheckResult rooms, List<StageItem> warnings)
        {
            foreach (CheckRow r in rooms.Rows.Where(r => r.Status == CheckStatus.Warn || r.Status == CheckStatus.Fail))
                warnings.Add(new StageItem
                {
                    Id = "rooms_" + r.Cells[0], Name = r.Cells[0], Ruling = r.Cells[0].StartsWith("Unplaced room", StringComparison.Ordinal) ? "A-13" : "",
                    Status = CheckStatus.Warn, Detail = $"{r.Ids.Count:N0}",
                    Fix = FixKind.ShowElements, FixLabel = "Select", Ids = r.Ids,
                });
        }
    }
}
