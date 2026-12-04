using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using CxPreflight.Core;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// Runs a full check on the active model. Runs on Revit's API thread: reads the model
    /// once (ModelFactsReader), then runs the checks and scoring in Core.
    /// </summary>
    /// <summary>The rules the last run used, so Inspect, A-04 and the fixes read the model the same way.</summary>
    internal sealed class LastRun
    {
        public LastRun(string title, Ruleset rules, Requirements req)
        {
            Title = title;
            Rules = rules;
            Req = req;
        }

        public string Title { get; }
        public Ruleset Rules { get; }
        public Requirements Req { get; }
    }

    internal static class ModelReader
    {
        /// <summary>Set after every full run on Revit's API thread; read there too.</summary>
        public static LastRun? Last { get; private set; }

        /// <summary>Minimum versions (Rules/versions.json), set by the host before a run.</summary>
        public static VersionRules? Versions { get; set; }

        /// <summary>
        /// A normal run: works out the file's COP edition and disciplines (sidebar setting, else the
        /// bound GUIDs / project log / file name), then checks against that edition's rules.
        /// </summary>
        public static ModelSummary ReadForFile(Document doc, IReadOnlyDictionary<string, Ruleset> editions, bool writeParity)
        {
            var (bindings, setup) = ModelFactsReader.ReadScopeInputs(doc);
            var catalogues = editions.Where(kv => kv.Value.Catalogue != null).ToDictionary(kv => kv.Key, kv => kv.Value.Catalogue!);
            EditionEvidence evidence = EditionEvidence.Detect(bindings, catalogues);
            FileScope scope = FileScope.Resolve(doc.Title, FileSettingsStore.Get(doc.Title), setup, evidence);

            // P3: the project the model belongs to. Its COP edition is the file's (K-04, one per project).
            var link = ProjectContext.Load(doc);
            if (link.Project != null && link.Project.Edition.Length > 0 && link.File != null)
            {
                scope.Edition = link.Project.Edition;
                scope.EditionSource = "from the project";
                scope.EditionKnown = true;
            }
            if (!editions.TryGetValue(scope.Edition, out Ruleset? rules))
                return new ModelSummary { DocumentTitle = doc.Title, RulesError = $"No rules for {CopEditions.Label(scope.Edition)} in the add-in's Rules folder.", Scope = scope };
            ModelSummary s = Read(doc, rules, writeParity, false, scope, catalogues, link.Policy);
            s.ProjectRoot = link.Root;
            s.Project = link.Project;
            s.ProjectFile = link.File;
            s.ProjectError = link.Error;
            if (link.File != null && s.Report != null && LastFacts != null)
            {
                var guids = Core.Checks.StageBuilder.Exported(LastFacts).Select(e => e.ExportGuid).Where(g => g.Length > 0).ToList();
                s.Record = Core.Project.ModelRecord.From(link.File.Id, LastFacts, s.Report.Stages, scope.Edition,
                    link.Policy.ModelOptionalKey ?? "", guids, Environment.UserName, DateTime.Now);
                s.ExportGuids = guids;
            }
            return s;
        }

        /// <summary>The facts of the last run (for the project record).</summary>
        internal static ModelFacts? LastFacts { get; private set; }

        /// <param name="rethrow">Let a failure in the checks propagate (parity runs) instead of reporting it in the summary.</param>
        /// <param name="scope">The file's edition and disciplines; null for a pyRevit-compatible parity run.</param>
        public static ModelSummary Read(Document doc, Ruleset? rules, bool writeParity, bool rethrow = false,
            FileScope? scope = null, IReadOnlyDictionary<string, ParameterCatalogue>? catalogues = null, Core.Project.ProjectPolicy? policy = null)
        {
            var clock = Stopwatch.StartNew();

            int elements = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .GetElementCount();

            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .Select(l => new LevelInfo(
                    l.Name,
                    UnitUtils.ConvertFromInternalUnits(l.Elevation, UnitTypeId.Millimeters),
                    l.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() == 1))
                .ToList();

            var summary = new ModelSummary
            {
                DocumentTitle = doc.Title,
                ElementCount = elements,
                Levels = levels,
            };

            if (rules != null)
            {
                try
                {
                    var checksClock = Stopwatch.StartNew();
                    var (facts, x, req) = ModelFactsReader.Read(doc, rules, scope?.Disciplines, policy?.ConditionNames.ToList());
                    LastFacts = facts;
                    ParameterAuditResult audit = ParameterAudit.Run(req, x.Bindings, new CategoryNames(x.CategoryNames), x.Index);

                    // K-22: CX instance parameters already bound must vary by group instance.
                    var bound = x.Bindings.GroupBy(b => b.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                    foreach (AuditRow row in audit.Rows.Where(r => !r.BuiltIn && r.Status != AuditStatus.Fail))
                        if (bound.TryGetValue(row.Name, out ParameterBinding? b) && b.IsInstance && b.VariesByGroup == false)
                            facts.NotVaryingByGroup.Add(row.Name);
                    // Revit refuses vary-by-group for some (categories that can't be grouped): not a problem.
                    if (facts.NotVaryingByGroup.Count > 0)
                    {
                        HashSet<string> cannot = ParameterInjector.CannotVary(doc, facts.NotVaryingByGroup);
                        facts.NotVaryingByGroup.RemoveAll(cannot.Contains);
                    }
                    facts.NotVaryingByGroup.Sort(StringComparer.Ordinal);

                    if (scope != null && catalogues != null)
                    {
                        ParameterAudit.Annotate(audit, x.Bindings, catalogues, scope);
                        if (rules.Mapping.IsRsp && catalogues.TryGetValue(scope.Edition, out ParameterCatalogue? spt))
                            audit.Injection = InjectionPlan.From(audit, spt, scope.Edition);
                    }
                    if (audit.Injection == null && facts.NotVaryingByGroup.Count > 0)
                        audit.Injection = new InjectionPlan { Edition = rules.Edition ?? "" };
                    if (audit.Injection != null)
                    {
                        audit.Injection.DocumentTitle = doc.Title;
                        audit.Injection.VaryByGroup.AddRange(facts.NotVaryingByGroup);
                        // Loading parameters from the wrong edition's file is hard to undo: wait until the edition is known.
                        if (scope != null && !scope.EditionKnown) audit.Injection.Blocked = "choose the COP edition first";
                    }
                    summary.Scope = scope;
                    summary.Report = PreflightRun.Run(facts, req, audit, rules.ExportStandard, Versions, policy);
                    Last = new LastRun(doc.Title, rules, req);
                    summary.IndexedElements = facts.Elements.Count;
                    summary.RulesVersion = (rules.Edition != null ? CopEditions.Label(rules.Edition) + " · " : "")
                        + rules.Mapping.SourceName + " " + rules.Mapping.MappingDate
                        + (rules.Checklist != null ? " · checklist " + rules.Checklist.Version : " · no checklist")
                        + (rules.ExportStandard != null ? "" : " · no RSP export standard");
                    checksClock.Stop();
                    summary.ChecksSeconds = checksClock.Elapsed.TotalSeconds;
                    if (writeParity) summary.ParityFile = WriteParity(doc, rules, x, facts, summary.Report, summary.ChecksSeconds);
                }
                catch (Exception ex) when (!rethrow)
                {
                    summary.RulesError = "The checks failed: " + ex.Message;
                    // Keep the detail for diagnosis; the panel shows only the message.
                    try
                    {
                        Directory.CreateDirectory(Parity.Folder);
                        File.WriteAllText(Path.Combine(Parity.Folder, Parity.SafeName(doc.Title) + ".preflight.error.txt"),
                            DateTime.Now.ToString("s") + "\n" + ex, new UTF8Encoding(false));
                    }
                    catch (Exception) { }
                }
            }

            clock.Stop();
            summary.CheckedAt = DateTime.Now;
            summary.DurationMs = clock.ElapsedMilliseconds;
            return summary;
        }

        /// <summary>Documents\CxPreflight\parity\&lt;model&gt;.preflight.json, the same format the pyRevit dump writes.</summary>
        private static string WriteParity(Document doc, Ruleset rules, ParameterInputs x, ModelFacts facts, PreflightReport report, double seconds)
        {
            var log = new Dictionary<string, object?>();
            if (x.LogJson != null)
            {
                try
                {
                    var full = MiniJson.Parse(x.LogJson).Obj();
                    log["setup"] = full.Get("setup");
                    log["checklist"] = full.Get("checklist");
                }
                catch (FormatException) { }
            }

            var f = new ParityFixture
            {
                Producer = "preflight " + typeof(ModelReader).Assembly.GetName().Version,
                ModelTitle = doc.Title,
                CreatedAt = ParityFixture.Now(),
                MappingSha256 = rules.MappingSha256,
                ChecklistSha256 = rules.ChecklistSha256,
                Log = log,
                CategoryNames = x.CategoryNames,
                Bindings = x.Bindings,
                Index = ParityFixture.Group(x.Index),
                Audit = report.Audit,
                DurationSeconds = Math.Round(seconds, 2),
                ExportView = facts.ExportViewName,
                CheckedElements = facts.Elements.Count,
                Checks = report.Results.ToList(),
            };

            Directory.CreateDirectory(Parity.Folder);
            string path = Path.Combine(Parity.Folder, Parity.SafeName(doc.Title) + ".preflight.json");
            File.WriteAllText(path, f.ToJson(), new UTF8Encoding(false));
            return path;
        }
    }
}
