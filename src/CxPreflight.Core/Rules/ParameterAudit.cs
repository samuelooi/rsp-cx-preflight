using System;
using System.Collections.Generic;
using System.Linq;

namespace CxPreflight.Core.Rules
{
    /// <summary>A project parameter binding as the audit sees it.</summary>
    public sealed class ParameterBinding
    {
        public ParameterBinding(string name, bool isInstance, IEnumerable<string> categories, bool isShared, Guid? guid = null)
        {
            Name = name;
            IsInstance = isInstance;
            Categories = new HashSet<string>(categories, StringComparer.Ordinal);
            IsShared = isShared;
            Guid = guid;
        }

        /// <summary>The shared parameter's GUID; null for project parameters (or when not recorded).</summary>
        public Guid? Guid { get; }

        public string Name { get; }
        public bool IsInstance { get; }
        /// <summary>Bound categories: built-in names (OST_...), or the display name for custom categories.</summary>
        public HashSet<string> Categories { get; }
        public bool IsShared { get; }
        public string Kind => IsInstance ? "Instance" : "Type";
        /// <summary>"Vary by group instance" (K-22); null when unknown (built-in, or not read).</summary>
        public bool? VariesByGroup { get; set; }
    }

    public enum AuditStatus { Pass, Warn, Fail }

    /// <summary>One row of the audit, with the same columns as the pyRevit Setup window.</summary>
    public sealed class AuditRow
    {
        public AuditStatus Status { get; set; }
        public string Name { get; set; } = "";
        /// <summary>"Instance", "Type", or "-" when not in the project.</summary>
        public string Binding { get; set; } = "";
        /// <summary>"Yes", "No (project param)", or "-".</summary>
        public string Shared { get; set; } = "";
        public string UsedBy { get; set; } = "";
        /// <summary>Categories it should be bound to but is not (OST_ dropped), or "not in project".</summary>
        public string MissingCategories { get; set; } = "";
        /// <summary>Which editions' parameter lists have it: "COP 3.1 + COP 4", "COP 4 only", … (set by <see cref="ParameterAudit.Annotate"/>).</summary>
        public string Editions { get; set; } = "";
        /// <summary>When the bound parameter's GUID is the other edition's: e.g. "bound from the COP 3.1 file".</summary>
        public string? GuidNote { get; set; }
        /// <summary>RSP CX Mapping's RSP_DataCategory for the rows in scope: "Type", "Instance", "Type, Instance", "Built In"; "" when not given.</summary>
        public string ExcelKind { get; set; } = "";
        /// <summary>Missing categories that come from elements in the model (exported as a class that needs it), not from the Excel.</summary>
        public string MissingFromModel { get; set; } = "";
        /// <summary>A Revit built-in parameter (RSP_DataCategory "Built In"): nothing to load.</summary>
        public bool BuiltIn { get; set; }
        /// <summary>Categories (OST_ names) to bind so the row passes: all expected ones when it isn't loaded, else the missing ones.</summary>
        public IReadOnlyList<string> AddCategories { get; set; } = Array.Empty<string>();
    }

    /// <summary>A CX parameter bound in the model that the selected edition does not use.</summary>
    public sealed class OtherEditionParam
    {
        public string Name { get; set; } = "";
        public string Edition { get; set; } = "";
    }

    public sealed class ParameterAuditResult
    {
        public IReadOnlyList<AuditRow> Rows { get; set; } = Array.Empty<AuditRow>();
        /// <summary>Required parameters not in the project at all.</summary>
        public int Missing { get; set; }
        /// <summary>Bound, but not to every category that needs them.</summary>
        public int Partial { get; set; }
        /// <summary>CX parameters in scope.</summary>
        public int Total { get; set; }
        /// <summary>Bound to every category that needs them.</summary>
        public int Complete => Total - Missing - Partial;
        public AuditStatus Status => Missing > 0 ? AuditStatus.Fail : Partial > 0 ? AuditStatus.Warn : AuditStatus.Pass;
        /// <summary>The edition and disciplines the audit used; null before <see cref="ParameterAudit.Annotate"/>.</summary>
        public FileScope? Scope { get; set; }
        /// <summary>Required parameters bound with the other edition's GUID.</summary>
        public int WrongEditionGuid { get; set; }
        /// <summary>Bound CX parameters only the other edition uses (not needed here).</summary>
        public List<OtherEditionParam> OtherEditionBound { get; } = new List<OtherEditionParam>();
        /// <summary>RSP CX Mapping parameters in scope only on rows with no RSP_Gateway yet: shown, not required.</summary>
        public List<string> NoGatewayYet { get; } = new List<string>();
        /// <summary>Excel category names that aren't Revit categories in this model (e.g. "Void"), so they can't be checked.</summary>
        public List<string> UnknownExcelCategories { get; } = new List<string>();
        /// <summary>"RSP CX Mapping" or "IFC-SG mapping".</summary>
        public string Source { get; set; } = "";
        /// <summary>What "Add missing parameters" would do for this file; null when there's no SPT file for the edition.</summary>
        public InjectionPlan? Injection { get; set; }

        public string Headline =>
            $"{Total} CX parameters in scope: {Missing} not in the project, {Partial} bound but missing categories.";
    }

    /// <summary>
    /// CX shared parameter audit: which required parameters are in the project, and bound
    /// to every category whose elements need them. Port of pyRevit cxfd/params.py audit.
    /// </summary>
    public static class ParameterAudit
    {
        /// <summary>
        /// {parameter name: categories} from the entities that use each parameter, plus the
        /// categories of elements that actually export as those entities. ARC parameters of
        /// entities the checklist covers come from the checklist's applicable requirements instead.
        /// </summary>
        public static Dictionary<string, HashSet<string>> ExpectedCategories(
            Requirements req, CategoryNames categories, IReadOnlyCollection<IfcInfo>? index) =>
            req.Mapping.IsRsp ? Expected(req, categories, index).All : LegacyExpectedCategories(req, categories, index);

        /// <summary>
        /// RSP CX Mapping: {parameter: categories} from the Excel's "Suggested Revit Representation",
        /// plus (separately) the categories of model elements that export as an entity + subtype using
        /// the parameter. The checklist's parameters and categories are added on top.
        /// </summary>
        private static Expectation Expected(Requirements req, CategoryNames categories, IReadOnlyCollection<IfcInfo>? index)
        {
            CxMapping cfg = req.Mapping;
            var x = new Expectation();
            var modelCats = new Dictionary<(string, string), HashSet<string>>();
            if (index != null)
                foreach (IfcInfo info in index)
                {
                    if (info.Category.Length == 0 || info.Excluded) continue;
                    string st = (string.IsNullOrEmpty(info.Subtype) ? info.RawSubtype : info.Subtype) ?? "";
                    var k = (info.Entity, (st.Length > 0 ? st : Checklist.NoSubtype).ToUpperInvariant());
                    if (!modelCats.TryGetValue(k, out var set)) modelCats[k] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(info.Category);
                }

            foreach (CxParam p in cfg.Params)
            {
                if (!req.Scope.Allows(p)) continue;
                string name = p.PropertyName.Trim();
                x.Excel(name);
                foreach (string c in p.RevitCategories ?? Array.Empty<string>())
                {
                    var resolved = categories.Resolve(c);
                    if (resolved.Count == 0) x.Unknown.Add(c);
                    x.Excel(name).UnionWith(resolved);
                }
                foreach (string st in p.AppliesTo)
                    if (modelCats.TryGetValue((p.IfcEntity, st.ToUpperInvariant()), out var mc)) x.Model(name).UnionWith(mc);
                foreach (RspRow r in p.RspRows ?? Array.Empty<RspRow>())
                    if (req.Scope.RowInScope(r)) x.Kind(name).Add(r.Kind);
            }
            // Checklist parameters are added on top; for a parameter the Excel already has, the Excel's
            // categories stand (the checklist's guesses, e.g. Rooms for AGF_BuildingTypology, don't).
            foreach (var kv in req.ExpectedCategories(categories, index))
                if (!x.FromExcel.ContainsKey(kv.Key)) x.Excel(kv.Key).UnionWith(kv.Value);
                else x.Excel(kv.Key);
            return x;
        }

        /// <summary>Revit's own parameters that the Excel lists without RSP_DataCategory "Built In".</summary>
        private static readonly HashSet<string> RevitBuiltIns = new HashSet<string>(StringComparer.Ordinal) { "Mark" };

        private sealed class Expectation
        {
            public readonly Dictionary<string, HashSet<string>> FromExcel = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            public readonly Dictionary<string, HashSet<string>> FromModel = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            public readonly Dictionary<string, HashSet<string>> Kinds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            public readonly SortedSet<string> Unknown = new SortedSet<string>(StringComparer.Ordinal);

            public HashSet<string> Excel(string n) => Get(FromExcel, n);
            public HashSet<string> Model(string n) => Get(FromModel, n);
            public HashSet<string> Kind(string n) => Get(Kinds, n);

            private static HashSet<string> Get(Dictionary<string, HashSet<string>> d, string n)
            {
                if (!d.TryGetValue(n, out var s)) d[n] = s = new HashSet<string>(StringComparer.Ordinal);
                return s;
            }

            public Dictionary<string, HashSet<string>> All
            {
                get
                {
                    var all = FromExcel.ToDictionary(kv => kv.Key, kv => new HashSet<string>(kv.Value, StringComparer.Ordinal), StringComparer.Ordinal);
                    foreach (var kv in FromModel) all[kv.Key].UnionWith(kv.Value);
                    return all;
                }
            }

            /// <summary>Every row in scope says "Built In": a Revit parameter, nothing to load.</summary>
            public bool BuiltIn(string n) => Kinds.TryGetValue(n, out var k) && k.Count > 0 && k.All(v => v == "Built In");

            public string KindText(string n) => Kinds.TryGetValue(n, out var k)
                ? string.Join(", ", k.Where(v => v.Length > 0).OrderBy(v => v == "Type" ? 0 : v == "Instance" ? 1 : 2))
                : "";
        }

        /// <summary>Industry mapping (and parity runs): categories guessed from each entity's default Revit categories.</summary>
        private static Dictionary<string, HashSet<string>> LegacyExpectedCategories(
            Requirements req, CategoryNames categories, IReadOnlyCollection<IfcInfo>? index)
        {
            CxMapping cfg = req.Mapping;
            var entCats = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (string ent in cfg.Entities)
                entCats[ent] = new HashSet<string>(IfcClass.CategoriesForEntity(ent), StringComparer.Ordinal);
            if (index != null)
                foreach (IfcInfo info in index)
                    if (info.Category.Length > 0 && entCats.TryGetValue(info.Entity, out var set))
                        set.Add(info.Category);

            var output = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            bool skipArc = req.Arc && req.Checklist != null;
            foreach (CxParam p in cfg.Params)
            {
                if (!req.Scope.Allows(p)) continue;
                if (skipArc && p.Discipline == "ARC" && req.CoveredEntities.Contains(p.IfcEntity)) continue;
                string name = p.PropertyName.Trim();
                if (!output.TryGetValue(name, out var cats)) output[name] = cats = new HashSet<string>(StringComparer.Ordinal);
                if (entCats.TryGetValue(p.IfcEntity, out var ec)) cats.UnionWith(ec);
            }
            foreach (var kv in req.ExpectedCategories(categories, index))
            {
                if (!output.TryGetValue(kv.Key, out var cats)) output[kv.Key] = cats = new HashSet<string>(StringComparer.Ordinal);
                cats.UnionWith(kv.Value);
            }
            return output;
        }

        /// <param name="bindings">The project's bindings in iteration order; a later duplicate name wins, as in pyRevit.</param>
        public static ParameterAuditResult Run(
            Requirements req, IEnumerable<ParameterBinding> bindings, CategoryNames categories, IReadOnlyCollection<IfcInfo>? index)
        {
            var bound = new Dictionary<string, ParameterBinding>(StringComparer.Ordinal);
            foreach (ParameterBinding b in bindings) bound[b.Name] = b;

            if (req.Mapping.IsRsp) return RunRsp(req, bound, categories, index);

            var expected = ExpectedCategories(req, categories, index);
            var rows = new List<AuditRow>();
            int missing = 0, partial = 0;

            foreach (string name in expected.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                var used = new List<string>(req.Mapping.EntitiesForParam(name, req.Scope));
                used.AddRange(req.ComponentsForParam(name).Select(c => c + " (checklist)"));
                string ents = string.Join(", ", used);

                if (!bound.TryGetValue(name, out ParameterBinding? b))
                {
                    rows.Add(new AuditRow { Status = AuditStatus.Fail, Name = name, Binding = "-", Shared = "-", UsedBy = ents, MissingCategories = "not in project" });
                    missing++;
                    continue;
                }
                var lacking = expected[name].Where(c => c.Length > 0 && !b.Categories.Contains(c))
                    .Select(c => c.Replace("OST_", ""))
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .ToList();
                string shared = b.IsShared ? "Yes" : "No (project param)";
                if (lacking.Count > 0)
                {
                    rows.Add(new AuditRow { Status = AuditStatus.Warn, Name = name, Binding = b.Kind, Shared = shared, UsedBy = ents, MissingCategories = string.Join(", ", lacking) });
                    partial++;
                }
                else
                {
                    rows.Add(new AuditRow { Status = AuditStatus.Pass, Name = name, Binding = b.Kind, Shared = shared, UsedBy = ents, MissingCategories = "" });
                }
            }

            // Stable sort, as Python's: failures first, then warnings, then passes; by name within each.
            var sorted = rows.OrderBy(r => r.Status == AuditStatus.Fail ? 0 : r.Status == AuditStatus.Warn ? 1 : 2).ToList();
            return new ParameterAuditResult { Rows = sorted, Missing = missing, Partial = partial, Total = expected.Count, Source = req.Mapping.SourceName };
        }

        /// <summary>The audit against RSP CX Mapping.xlsx (the source of truth).</summary>
        private static ParameterAuditResult RunRsp(Requirements req, Dictionary<string, ParameterBinding> bound,
            CategoryNames categories, IReadOnlyCollection<IfcInfo>? index)
        {
            Expectation x = Expected(req, categories, index);
            var all = x.All;
            var rows = new List<AuditRow>();
            int missing = 0, partial = 0;
            static string Names(IEnumerable<string> cats) =>
                string.Join(", ", cats.Select(c => c.Replace("OST_", "")).OrderBy(c => c, StringComparer.Ordinal));

            foreach (string name in x.FromExcel.Keys.OrderBy(n => n, StringComparer.Ordinal))
            {
                var used = new List<string>(req.Mapping.EntitiesForParam(name, req.Scope));
                used.AddRange(req.ComponentsForParam(name).Select(c => c + " (checklist)"));
                var row = new AuditRow { Name = name, UsedBy = string.Join(", ", used), ExcelKind = x.KindText(name) };

                if (!bound.TryGetValue(name, out ParameterBinding? b))
                {
                    if (x.BuiltIn(name) || RevitBuiltIns.Contains(name))
                    {
                        row.Status = AuditStatus.Pass; row.Binding = "Revit built-in"; row.Shared = "-"; row.BuiltIn = true;
                    }
                    else
                    {
                        row.Status = AuditStatus.Fail; row.Binding = "-"; row.Shared = "-"; row.MissingCategories = "not in project";
                        row.AddCategories = all[name].Where(c => c.Length > 0).OrderBy(c => c, StringComparer.Ordinal).ToList();
                        missing++;
                    }
                    rows.Add(row);
                    continue;
                }

                row.Binding = b.Kind;
                row.Shared = b.IsShared ? "Yes" : "No (project param)";
                var fromExcel = x.FromExcel[name].Where(c => c.Length > 0 && !b.Categories.Contains(c)).ToList();
                var fromModel = x.FromModel.TryGetValue(name, out var mc)
                    ? mc.Where(c => c.Length > 0 && !b.Categories.Contains(c) && !fromExcel.Contains(c)).ToList()
                    : new List<string>();
                row.MissingCategories = Names(fromExcel.Concat(fromModel));
                row.MissingFromModel = Names(fromModel);
                row.AddCategories = fromExcel.Concat(fromModel).OrderBy(c => c, StringComparer.Ordinal).ToList();
                row.Status = fromExcel.Count + fromModel.Count > 0 ? AuditStatus.Warn : AuditStatus.Pass;
                if (row.Status == AuditStatus.Warn) partial++;
                rows.Add(row);
            }

            var result = new ParameterAuditResult
            {
                Rows = rows.OrderBy(r => r.Status == AuditStatus.Fail ? 0 : r.Status == AuditStatus.Warn ? 1 : 2).ToList(),
                Missing = missing,
                Partial = partial,
                Total = rows.Count,
                Source = req.Mapping.SourceName,
            };
            result.UnknownExcelCategories.AddRange(x.Unknown);

            // In scope but only on rows with no RSP_Gateway: listed, not required yet.
            Scope open = req.Scope.RowsWithNoGateway();
            result.NoGatewayYet.AddRange(req.Mapping.Params
                .Where(p => open.Allows(p))
                .Select(p => p.PropertyName.Trim())
                .Where(n => !x.FromExcel.ContainsKey(n))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal));
            return result;
        }

        /// <summary>
        /// Tags each row with the editions that have the parameter, flags bindings whose GUID is the
        /// other edition's, and lists bound CX parameters that only the other edition uses. Counts
        /// are not changed: an IFC property is exported by name, so a parameter from the other
        /// edition's file still exports, but loading the right file avoids GUID clashes later.
        /// </summary>
        public static void Annotate(ParameterAuditResult result, IEnumerable<ParameterBinding> bindings,
            IReadOnlyDictionary<string, ParameterCatalogue> catalogues, FileScope scope)
        {
            result.Scope = scope;
            string me = scope.Edition, other = CopEditions.Other(me);
            catalogues.TryGetValue(me, out ParameterCatalogue? mine);
            catalogues.TryGetValue(other, out ParameterCatalogue? theirs);
            var bound = new Dictionary<string, ParameterBinding>(StringComparer.Ordinal);
            foreach (ParameterBinding b in bindings) bound[b.Name] = b;

            foreach (AuditRow r in result.Rows)
            {
                bool inMine = mine?.IsCx(r.Name) == true, inTheirs = theirs?.IsCx(r.Name) == true;
                r.Editions = inMine && inTheirs ? $"{CopEditions.Label(CopEditions.Cop31)} + {CopEditions.Label(CopEditions.Cop4)}"
                    : inMine ? CopEditions.Label(me) + " only"
                    : inTheirs ? CopEditions.Label(other) + " only"
                    : "not in the SPT list";
                if (bound.TryGetValue(r.Name, out ParameterBinding? b) && b.Guid is Guid g && mine != null && theirs != null
                    && mine.ByName.TryGetValue(r.Name, out CatalogueParam? m) && m.Guid != g
                    && theirs.ByName.TryGetValue(r.Name, out CatalogueParam? t) && t.Guid == g)
                {
                    r.GuidNote = $"bound from the {CopEditions.Label(other)} file (GUID {g})";
                    result.WrongEditionGuid++;
                }
            }

            if (mine != null && theirs != null)
            {
                var required = new HashSet<string>(result.Rows.Select(r => r.Name), StringComparer.Ordinal);
                foreach (ParameterBinding b in bound.Values.OrderBy(b => b.Name, StringComparer.Ordinal))
                    if (!required.Contains(b.Name) && theirs.IsCx(b.Name) && !mine.IsCx(b.Name))
                        result.OtherEditionBound.Add(new OtherEditionParam { Name = b.Name, Edition = other });
            }
        }
    }
}
