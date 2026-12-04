using System;
using System.Collections.Generic;
using System.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    /// <summary>
    /// One CX parameter requirement: a row of the IFC-SG mapping, or a checklist rule
    /// in the same shape (Python: the 'param' dicts in config.py / checklist.to_param).
    /// </summary>
    public sealed class CxParam
    {
        public string PropertyName { get; set; } = "";
        public string? DisplayName { get; set; }
        public string IfcEntity { get; set; } = "";
        public IReadOnlyList<string> AppliesTo { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> Agency { get; set; } = Array.Empty<string>();
        public string? Discipline { get; set; }
        /// <summary>Every discipline whose mapping rows use this parameter (the edition files list them all; older files only <see cref="Discipline"/>).</summary>
        public IReadOnlyList<string> Disciplines { get; set; } = Array.Empty<string>();
        public string? PropertyType { get; set; }
        public string? Unit { get; set; }
        public IReadOnlyList<string>? AcceptedValues { get; set; }
        public (double Min, double Max)? Range { get; set; }
        public string? Pset { get; set; }
        /// <summary>"mapping" or "checklist".</summary>
        public string Source { get; set; } = "mapping";
        public List<string> RuleIds { get; } = new List<string>();
        public List<string> Requirements { get; } = new List<string>();
        public string Conditional { get; set; } = "";
        /// <summary>RSP CX Mapping only: the Excel's "Suggested Revit Representation" (category display names).</summary>
        public IReadOnlyList<string>? RevitCategories { get; set; }
        /// <summary>RSP CX Mapping only: the Excel rows behind this parameter; null for the industry mapping.</summary>
        public IReadOnlyList<RspRow>? RspRows { get; set; }
    }

    /// <summary>One row of RSP CX Mapping.xlsx as it scopes a parameter: who, at which gateway, and how it's modelled.</summary>
    public sealed class RspRow
    {
        public string Discipline { get; set; } = "";
        /// <summary>RSP_Gateway: "DG", "CG", or "" when the row has no gateway yet.</summary>
        public string Gateway { get; set; } = "";
        /// <summary>RSP_DataCategory: "Instance", "Type", "Built In", or "".</summary>
        public string Kind { get; set; } = "";
        /// <summary>RSP_COPVersion: "3.1" or "4".</summary>
        public string Cop { get; set; } = "";
    }

    /// <summary>
    /// The IFC-SG mapping (cx_ifc_config.json), parsed from BCA's industry mapping Excel.
    /// Port of pyRevit cxfd/config.py CxConfig.
    /// </summary>
    public sealed class CxMapping
    {
        public const string SpaceSheetRef = "refer to space values sheet";

        private readonly Dictionary<string, HashSet<string>> _subtypes = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        private CxMapping(string path) => Path = path;

        public string Path { get; }
        public IDictionary<string, object?> Meta { get; private set; } = new Dictionary<string, object?>();
        public IReadOnlyList<CxParam> Params { get; private set; } = Array.Empty<CxParam>();
        public Dictionary<string, List<CxParam>> ByEntity { get; } = new Dictionary<string, List<CxParam>>(StringComparer.Ordinal);
        public IDictionary<string, object?> SpaceValues { get; private set; } = new Dictionary<string, object?>();
        /// <summary>Every IFC entity with parameters or known subtypes.</summary>
        public HashSet<string> Entities { get; } = new HashSet<string>(StringComparer.Ordinal);

        public string MappingDate => Meta.Str("latest_mapping_date") ?? Meta.Str("generated_at") ?? "-";
        /// <summary>"3.1" or "4" for files built by tools/rules; null for older files.</summary>
        public string? CopEdition => Meta.Str("cop_edition");
        /// <summary>Built from RSP CX Mapping.xlsx (the source of truth), with Revit categories and RSP_ columns per row.</summary>
        public bool IsRsp => Meta.Str("source") == "RSP CX Mapping";
        /// <summary>"RSP CX Mapping" or "IFC-SG mapping", for labels.</summary>
        public string SourceName => IsRsp ? "RSP CX Mapping" : "IFC-SG mapping";

        public static CxMapping Parse(string json, string path = "")
        {
            var data = MiniJson.Parse(json).Obj() ?? throw new FormatException("The IFC-SG mapping is not a JSON object.");
            var m = new CxMapping(path)
            {
                Meta = data.Get("metadata").Obj() ?? new Dictionary<string, object?>(),
                SpaceValues = data.Get("space_values").Obj() ?? new Dictionary<string, object?>(),
            };

            var ps = new List<CxParam>();
            foreach (var p in data.Objs("parameters"))
            {
                var acc = p.Get("accepted_values") as List<object?>;
                var discs = p.Strs("disciplines").ToList();
                if (discs.Count == 0 && !string.IsNullOrEmpty(p.Str("discipline"))) discs.Add(p.Str("discipline")!);
                ps.Add(new CxParam
                {
                    Disciplines = discs,
                    PropertyName = p.Str("property_name") ?? "",
                    DisplayName = p.Str("display_name"),
                    IfcEntity = p.Str("ifc_entity") ?? "",
                    AppliesTo = p.Strs("applies_to").ToList(),
                    Agency = p.Strs("agency").Select(Agencies.Normalize).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList(),
                    Discipline = p.Str("discipline"),
                    PropertyType = p.Str("property_type"),
                    Unit = p.Str("unit"),
                    AcceptedValues = acc?.OfType<string>().ToList(),
                    Range = RangeOf(p.Get("range")),
                    Source = "mapping",
                    RevitCategories = p.Get("revit_categories") is List<object?> rc ? rc.OfType<string>().ToList() : null,
                    RspRows = p.Get("rsp_rows") is List<object?> rr
                        ? rr.OfType<IDictionary<string, object?>>().Select(r => new RspRow
                        {
                            Discipline = r.Str("discipline") ?? "",
                            Gateway = (r.Str("gateway") ?? "").ToUpperInvariant(),
                            Kind = r.Str("kind") ?? "",
                            Cop = r.Str("cop") ?? "",
                        }).ToList()
                        : null,
                });
            }
            m.Params = ps;

            foreach (CxParam p in ps)
            {
                if (!m.ByEntity.TryGetValue(p.IfcEntity, out var list)) m.ByEntity[p.IfcEntity] = list = new List<CxParam>();
                list.Add(p);
                foreach (string st in p.AppliesTo) m.SubtypeSet(p.IfcEntity).Add(st.ToUpperInvariant());
            }
            foreach (var t in data.Objs("ifc_types"))
            {
                string st = t.Str("subtype_id") ?? "";
                if (st.Length > 0) m.SubtypeSet(t.Str("ifc_entity") ?? "").Add(st.ToUpperInvariant());
            }
            m.Entities.UnionWith(m.ByEntity.Keys);
            m.Entities.UnionWith(m._subtypes.Keys);
            return m;
        }

        private static (double, double)? RangeOf(object? v)
        {
            if (v is List<object?> l && l.Count >= 2 && l[0] is double a && l[1] is double b) return (a, b);
            return null;
        }

        private HashSet<string> SubtypeSet(string entity)
        {
            if (!_subtypes.TryGetValue(entity, out var s)) _subtypes[entity] = s = new HashSet<string>(StringComparer.Ordinal);
            return s;
        }

        /// <summary>Valid CX subtypes (upper case) for an IFC entity; empty when unknown.</summary>
        public IReadOnlyCollection<string> Subtypes(string entity) =>
            _subtypes.TryGetValue(entity ?? "", out var s) ? s : (IReadOnlyCollection<string>)Array.Empty<string>();

        /// <summary>Accept subtypes the RSP checklist knows (newer mapping) as valid CX subtypes.</summary>
        public void AddSubtypes(IReadOnlyDictionary<string, HashSet<string>> byEntity)
        {
            foreach (var kv in byEntity)
            {
                SubtypeSet(kv.Key).UnionWith(kv.Value.Select(s => s.ToUpperInvariant()));
                Entities.Add(kv.Key);
            }
        }

        /// <summary>Parameters required for one IFC entity + subtype, merged by name (agencies combined).</summary>
        public IReadOnlyList<CxParam> Required(string entity, string? subtype, Scope? scope = null)
        {
            if (string.IsNullOrEmpty(subtype)) return Array.Empty<CxParam>();
            string st = subtype!.ToUpperInvariant();
            var merged = new Dictionary<string, CxParam>(StringComparer.Ordinal);
            if (!ByEntity.TryGetValue(entity ?? "", out var list)) return Array.Empty<CxParam>();
            foreach (CxParam p in list)
            {
                if (!p.AppliesTo.Any(a => a.ToUpperInvariant() == st)) continue;
                if (scope != null && !scope.Allows(p)) continue;
                if (merged.TryGetValue(p.PropertyName, out CxParam? prev))
                {
                    var copy = Clone(prev);
                    copy.Agency = prev.Agency.Union(p.Agency).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList();
                    merged[p.PropertyName] = copy;
                }
                else merged[p.PropertyName] = p;
            }
            return merged.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList();
        }

        /// <summary>Accepted values, resolving the "refer to space values sheet" reference (config.accepted).</summary>
        public IReadOnlyList<string>? Accepted(CxParam p)
        {
            var vals = p.AcceptedValues;
            if (vals == null || vals.Count == 0) return null;
            if (vals.Count == 1 && vals[0].Trim().ToLowerInvariant() == SpaceSheetRef)
            {
                var sheet = SpaceValues.Get(p.PropertyName) as List<object?>;
                return sheet != null && sheet.Count > 0 ? sheet.OfType<string>().ToList() : null;
            }
            return vals;
        }

        /// <summary>The IFC entities that use a parameter name, sorted.</summary>
        public IReadOnlyList<string> EntitiesForParam(string name, Scope? scope = null) =>
            Params.Where(p => p.PropertyName == name && (scope == null || scope.Allows(p)))
                .Select(p => p.IfcEntity).Distinct(StringComparer.Ordinal).OrderBy(e => e, StringComparer.Ordinal).ToList();

        private static CxParam Clone(CxParam p)
        {
            var c = new CxParam
            {
                PropertyName = p.PropertyName, DisplayName = p.DisplayName, IfcEntity = p.IfcEntity, AppliesTo = p.AppliesTo,
                Agency = p.Agency, Discipline = p.Discipline, Disciplines = p.Disciplines, PropertyType = p.PropertyType, Unit = p.Unit,
                AcceptedValues = p.AcceptedValues, Range = p.Range, Pset = p.Pset, Source = p.Source, Conditional = p.Conditional,
                RevitCategories = p.RevitCategories, RspRows = p.RspRows,
            };
            c.RuleIds.AddRange(p.RuleIds);
            c.Requirements.AddRange(p.Requirements);
            return c;
        }
    }

    public static class Agencies
    {
        /// <summary>The mapping spells some agencies inconsistently ('NPARKS' / 'NParks'); 'All' means every agency.</summary>
        public static string Normalize(string? a)
        {
            string u = (a ?? "").Trim().ToUpperInvariant();
            return u == "NPARKS" ? "NParks" : u == "ALL" ? "All" : u;
        }
    }

    /// <summary>What a project checks: agencies and disciplines from Project Setup (Python: config.Scope).</summary>
    public sealed class Scope
    {
        private static readonly Dictionary<string, string> GatewayCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Design Gateway"] = "DG",
            ["Construction Gateway"] = "CG",
            ["DG"] = "DG",
            ["CG"] = "CG",
        };

        public Scope(IEnumerable<string>? agencies = null, IEnumerable<string>? disciplines = null, IEnumerable<string>? gateways = null)
        {
            Agencies = new HashSet<string>((agencies ?? Array.Empty<string>()).Select(Rules.Agencies.Normalize), StringComparer.Ordinal);
            Disciplines = new HashSet<string>(disciplines ?? Array.Empty<string>(), StringComparer.Ordinal);
            Gateways = gateways == null ? null : new HashSet<string>(gateways, StringComparer.Ordinal);
        }

        public HashSet<string> Agencies { get; }
        public HashSet<string> Disciplines { get; }
        /// <summary>
        /// Gateway codes whose RSP rows are required (DG, CG). Rows with no RSP_Gateway are never
        /// required. Null: no gateway filter. Only RSP CX Mapping rows carry a gateway.
        /// </summary>
        public HashSet<string>? Gateways { get; }

        /// <summary>The project gateway as codes: its own code when set, else both DG and CG.</summary>
        public static string[] GatewaysOf(ProjectSetup setup) =>
            GatewayCodes.TryGetValue(setup.Gateway ?? "", out string? gw) ? new[] { gw } : new[] { "DG", "CG" };

        /// <summary>RSP: every agency applies on every project, so only disciplines and the gateway narrow the scope.</summary>
        public static Scope FromSetup(ProjectSetup setup) => new Scope(null, setup.Disciplines, GatewaysOf(setup));

        /// <summary>The same scope, but only the RSP rows with no RSP_Gateway yet.</summary>
        public Scope RowsWithNoGateway() => new Scope(Agencies, Disciplines, new[] { "" });

        public bool Allows(CxParam p)
        {
            var ags = new HashSet<string>(p.Agency.Select(Rules.Agencies.Normalize), StringComparer.Ordinal);
            if (Agencies.Count > 0 && !ags.Contains("All") && !Agencies.Overlaps(ags)) return false;
            if (p.RspRows != null)
                return p.RspRows.Any(RowInScope);
            if (Disciplines.Count > 0)
            {
                // A parameter several disciplines use is in scope when any of them is.
                IEnumerable<string> its = p.Disciplines.Count > 0 ? p.Disciplines : new[] { p.Discipline ?? "" };
                if (!its.Any(Disciplines.Contains)) return false;
            }
            return true;
        }

        /// <summary>An RSP row counts when its discipline is in scope and its gateway is the project's.</summary>
        public bool RowInScope(RspRow r) =>
            (Disciplines.Count == 0 || Disciplines.Contains(r.Discipline))
            && (Gateways == null || Gateways.Contains(r.Gateway));

        public string Describe()
        {
            string a = Agencies.Count > 0 ? string.Join(", ", Agencies.OrderBy(x => x, StringComparer.Ordinal)) : "all agencies";
            string d = Disciplines.Count > 0 ? string.Join(", ", Disciplines.OrderBy(x => x, StringComparer.Ordinal)) : "all disciplines";
            return a + " | " + d;
        }
    }

    /// <summary>
    /// The parts of the pyRevit project log (extensible storage on Project Information)
    /// that decide what is required: the setup and the checklist statuses.
    /// </summary>
    public sealed class ProjectSetup
    {
        public string? Gateway { get; set; }
        public IReadOnlyList<string>? Disciplines { get; set; }
        public bool Amendment { get; set; }
        /// <summary>Checklist requirement id -> "applies" | "tbc" | "na". Missing means "applies".</summary>
        public Dictionary<string, string> ChecklistStatus { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>"Not required" marks: element UniqueId -> parameter names (they count as met).</summary>
        public Dictionary<string, HashSet<string>> NotRequired { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        /// <summary>True when the log had a setup at all.</summary>
        public bool HasSetup { get; set; }

        public static ProjectSetup FromLog(IDictionary<string, object?>? log)
        {
            var setup = log.Get("setup").Obj();
            var s = new ProjectSetup
            {
                Gateway = setup.Str("gateway"),
                Disciplines = setup.Get("disciplines") is List<object?> ds ? ds.OfType<string>().ToList() : null,
                Amendment = setup.Flag("amendment"),
                HasSetup = setup != null && setup.Count > 0,
            };
            var marks = log.Get("not_required").Obj();
            if (marks != null)
                foreach (var kv in marks)
                    if (kv.Value.Obj() is IDictionary<string, object?> byParam && byParam.Count > 0)
                        s.NotRequired[kv.Key] = new HashSet<string>(byParam.Keys, StringComparer.Ordinal);
            var status = log.Get("checklist").Obj().Get("status").Obj();
            if (status != null)
                foreach (var kv in status)
                {
                    string st = kv.Value.Obj().Str("status") ?? "";
                    if (st.Length > 0) s.ChecklistStatus[kv.Key] = st;
                }
            return s;
        }

        public static ProjectSetup FromLogJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new ProjectSetup();
            try { return FromLog(MiniJson.Parse(json!).Obj()); }
            catch (FormatException) { return new ProjectSetup(); } // pyRevit falls back to the default log too
        }

        public string StatusOf(string requirementId) =>
            ChecklistStatus.TryGetValue(requirementId, out string? s) && s.Length > 0 ? s : "applies";
    }
}
