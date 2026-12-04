using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    using JObj = IDictionary<string, object?>;

    /// <summary>
    /// The RSP CX requirements checklist for architecture (cx_arc_requirements_rules.json):
    /// per gateway and agency, the requirements, the components that show them in the model,
    /// and the parameter rules for each component representation.
    /// Port of pyRevit cxfd/checklist.py Checklist.
    /// </summary>
    public sealed class Checklist
    {
        public const string NoSubtype = "N.A";

        /// <summary>A parameter rule with the component and representation that own it.</summary>
        public sealed class RuleHit
        {
            public RuleHit(JObj component, JObj representation, JObj rule)
            {
                Component = component;
                Representation = representation;
                Rule = rule;
            }

            public JObj Component { get; }
            public JObj Representation { get; }
            public JObj Rule { get; }
        }

        private Checklist(string path) => Path = path;

        public string Path { get; }
        public JObj Meta { get; private set; } = new Dictionary<string, object?>();
        public IReadOnlyList<JObj> Requirements { get; private set; } = Array.Empty<JObj>();
        public IReadOnlyList<JObj> Components { get; private set; } = Array.Empty<JObj>();
        public JObj Enums { get; private set; } = new Dictionary<string, object?>();
        public Dictionary<string, RuleHit> Rules { get; } = new Dictionary<string, RuleHit>(StringComparer.Ordinal);
        /// <summary>IFC entity -> subtypes the checklist knows (upper case; "N.A" when none).</summary>
        public Dictionary<string, HashSet<string>> Subtypes { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        public string Version =>
            $"{Meta.Str("rules_version") ?? "?"} (COP {Meta.Str("cop_edition") ?? "?"}, {Meta.Str("mapping_version") ?? "?"})";

        public static Checklist Parse(string json, string path = "")
        {
            var data = MiniJson.Parse(json).Obj() ?? throw new FormatException("The checklist is not a JSON object.");
            var c = new Checklist(path)
            {
                Meta = data.Get("meta").Obj() ?? new Dictionary<string, object?>(),
                Requirements = data.Objs("requirements").ToList(),
                Components = data.Objs("components").ToList(),
                Enums = data.Get("enums").Obj() ?? new Dictionary<string, object?>(),
            };
            foreach (JObj comp in c.Components)
                foreach (JObj rep in comp.Objs("representations"))
                {
                    string ent = rep.Str("ifc_entity") ?? "";
                    if (!c.Subtypes.TryGetValue(ent, out var set)) c.Subtypes[ent] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.UnionWith(SubtypeNames(rep, upper: true));
                    foreach (JObj r in rep.Objs("params"))
                        c.Rules[r.Str("rule_id") ?? ""] = new RuleHit(comp, rep, r);
                }
            return c;
        }

        /// <summary>The representation's subtype names, or ["N.A"] when it lists none.</summary>
        public static IReadOnlyList<string> SubtypeNames(JObj rep, bool upper)
        {
            var names = rep.Objs("subtypes").Select(s => s.Str("name") ?? "").Select(n => upper ? n.ToUpperInvariant() : n).ToList();
            return names.Count > 0 ? names : new List<string> { NoSubtype };
        }

        /// <summary>A rule's subtypes: its own list, else its representation's, else "N.A".</summary>
        public static IReadOnlyList<string> RuleSubtypes(JObj rule, JObj rep)
        {
            var own = rule.Strs("applies_to_subtypes").ToList();
            return own.Count > 0 ? own : SubtypeNames(rep, upper: false);
        }

        public IReadOnlyList<string>? Allowed(JObj rule)
        {
            object? a = rule.Get("allowed");
            if (a is List<object?> l) return l.Count > 0 ? l.OfType<string>().ToList() : null;
            if (a.Obj() is JObj d && d.Str("enum_ref") is string er && er.Length > 0)
            {
                var vals = Enums.Get(er) as List<object?>;
                return vals != null && vals.Count > 0 ? vals.OfType<string>().ToList() : null;
            }
            return null;
        }

        public (double, double)? RangeOf(JObj rule)
        {
            if (rule.Get("allowed").Obj() is JObj d && d.Str("range") is string r && r.Length > 0)
            {
                Match m = Regex.Match(r, @"^\s*(-?[\d.]+)\s*(?:to|-)\s*(-?[\d.]+)\s*$");
                if (m.Success
                    && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lo)
                    && double.TryParse(m.Groups[2].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double hi))
                    return (lo, hi);
            }
            return null;
        }

        /// <summary>A rule in the same shape as a mapping parameter.</summary>
        public CxParam ToParam(JObj rule)
        {
            var p = new CxParam
            {
                PropertyName = (rule.Str("name") ?? "").Trim(),
                DisplayName = rule.Str("label"),
                PropertyType = rule.Str("type"),
                Unit = string.IsNullOrEmpty(rule.Str("unit")) ? null : rule.Str("unit"),
                AcceptedValues = Allowed(rule),
                Range = RangeOf(rule),
                Agency = rule.Strs("agencies").ToList(),
                Discipline = "ARC",
                Disciplines = new[] { "ARC" },
                Pset = rule.Str("pset"),
                Source = "checklist",
                Conditional = rule.Str("conditional") ?? "",
            };
            p.RuleIds.Add(rule.Str("rule_id") ?? "");
            return p;
        }
    }

    /// <summary>
    /// Required parameters per (IFC entity, subtype): the checklist decides for ARC elements it
    /// covers (applicable requirements only), the IFC-SG mapping for everything else.
    /// Port of pyRevit cxfd/checklist.py Requirements.
    /// </summary>
    public sealed class Requirements
    {
        private readonly Dictionary<(string, string), Dictionary<string, CxParam>> _rules = new Dictionary<(string, string), Dictionary<string, CxParam>>();
        private readonly Dictionary<(string, string), HashSet<string>> _na = new Dictionary<(string, string), HashSet<string>>();

        public Requirements(CxMapping mapping, Checklist? checklist, ProjectSetup setup)
        {
            Mapping = mapping;
            Checklist = checklist;
            Setup = setup;
            Scope = Scope.FromSetup(setup);
            Gateways = Scope.GatewaysOf(setup);
            Amendment = setup.Amendment;
            Arc = Scope.Disciplines.Count == 0 || Scope.Disciplines.Contains("ARC");
            if (checklist == null) return;

            foreach (JObj c in checklist.Components)
                foreach (JObj rep in c.Objs("representations"))
                {
                    string ent = rep.Str("ifc_entity") ?? "";
                    CoveredEntities.Add(ent);
                    foreach (string s in Checklist.SubtypeNames(rep, upper: true)) Covered.Add((ent, s));
                }

            var naRules = new Dictionary<(string, string), Dictionary<string, CxParam>>();
            foreach (JObj r in checklist.Requirements)
            {
                if (Array.IndexOf(Gateways, r.Str("gateway")) < 0) continue;
                InScope.Add(r);
                string rid = r.Str("id") ?? "";
                bool applies = setup.StatusOf(rid) != "na";
                if (applies) Applicable.Add(r);
                var target = applies ? _rules : naRules;
                foreach (RuleUse use in RuleUses(checklist, r))
                {
                    foreach (string s in Checklist.RuleSubtypes(use.Hit.Rule, use.Hit.Representation))
                    {
                        var key = (use.Hit.Representation.Str("ifc_entity") ?? "", s.ToUpperInvariant());
                        if (!target.TryGetValue(key, out var d)) target[key] = d = new Dictionary<string, CxParam>(StringComparer.Ordinal);
                        string name = (use.Hit.Rule.Str("name") ?? "").Trim();
                        if (!d.TryGetValue(name, out CxParam? p)) d[name] = p = checklist.ToParam(use.Hit.Rule);
                        else if (!p.RuleIds.Contains(use.Hit.Rule.Str("rule_id") ?? "")) p.RuleIds.Add(use.Hit.Rule.Str("rule_id") ?? "");
                        if (!p.Requirements.Contains(rid)) p.Requirements.Add(rid);
                    }
                }
            }
            foreach (var kv in naRules)
            {
                var only = new HashSet<string>(kv.Value.Keys, StringComparer.Ordinal);
                if (_rules.TryGetValue(kv.Key, out var applied)) only.ExceptWith(applied.Keys);
                if (only.Count > 0) _na[kv.Key] = only;
            }
        }

        public CxMapping Mapping { get; }
        public Checklist? Checklist { get; }
        public ProjectSetup Setup { get; }
        public Scope Scope { get; }
        public string[] Gateways { get; }
        public bool Amendment { get; }
        /// <summary>True when architecture is in scope (no disciplines set, or ARC among them).</summary>
        public bool Arc { get; }
        public List<JObj> InScope { get; } = new List<JObj>();
        public List<JObj> Applicable { get; } = new List<JObj>();
        public HashSet<(string Entity, string Subtype)> Covered { get; } = new HashSet<(string, string)>();
        public HashSet<string> CoveredEntities { get; } = new HashSet<string>(StringComparer.Ordinal);

        private readonly struct RuleUse
        {
            public RuleUse(Checklist.RuleHit hit) => Hit = hit;
            public Checklist.RuleHit Hit { get; }
        }

        /// <summary>
        /// The parameter rules a requirement uses: items in ARC scope, their representations' rule
        /// ids, skipping amendment-only rules unless this is an amendment submission.
        /// </summary>
        private IEnumerable<RuleUse> RuleUses(Checklist cl, JObj requirement)
        {
            foreach (JObj it in requirement.Objs("items"))
            {
                if (!it.Flag("in_arc_scope")) continue;
                foreach (JObj irep in it.Objs("representations"))
                    foreach (string rid in irep.Strs("param_rule_ids"))
                    {
                        if (!cl.Rules.TryGetValue(rid, out Checklist.RuleHit? hit)) continue;
                        if (hit.Rule.Flag("conditional") && !Amendment) continue;
                        yield return new RuleUse(hit);
                    }
            }
        }

        public bool ChecklistDecides(string entity, string? subtype) =>
            Arc && Checklist != null && Covered.Contains((entity, (subtype ?? "").ToUpperInvariant()));

        /// <summary>Parameters required on one element of this IFC entity + subtype, sorted by name.</summary>
        public IReadOnlyList<CxParam> Required(string entity, string? subtype)
        {
            if (string.IsNullOrEmpty(subtype)) return Array.Empty<CxParam>();
            var key = (entity, subtype!.ToUpperInvariant());
            var output = new Dictionary<string, CxParam>(StringComparer.Ordinal);
            bool decides = ChecklistDecides(entity, subtype);
            if (decides && _rules.TryGetValue(key, out var d))
                foreach (var kv in d) output[kv.Key] = kv.Value;
            foreach (CxParam p in Mapping.Required(entity, subtype, Scope))
            {
                // The industry mapping's ARC rows give way to the checklist; RSP CX Mapping rows add to it.
                if (decides && p.Discipline == "ARC" && !Mapping.IsRsp) continue;
                string n = p.PropertyName.Trim();
                if (!output.ContainsKey(n)) output[n] = p;
            }
            return output.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value).ToList();
        }

        /// <summary>Parameters this element would need if the requirements marked Not applicable applied.</summary>
        public IReadOnlyList<string> NotApplicable(string entity, string? subtype)
        {
            if (string.IsNullOrEmpty(subtype)) return Array.Empty<string>();
            return _na.TryGetValue((entity, subtype!.ToUpperInvariant()), out var s)
                ? s.OrderBy(x => x, StringComparer.Ordinal).ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();
        }

        public ISet<string> ChecklistParamNames() =>
            new HashSet<string>(_rules.Values.SelectMany(d => d.Keys), StringComparer.Ordinal);

        /// <summary>
        /// {parameter name: categories} for checklist parameters of applicable requirements: the
        /// Revit categories the checklist names, plus those of elements that export as the entity.
        /// </summary>
        public Dictionary<string, HashSet<string>> ExpectedCategories(CategoryNames categories, IEnumerable<IfcInfo>? index)
        {
            var output = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            if (Checklist == null || !Arc) return output;

            var keyCats = new Dictionary<(string, string), HashSet<string>>();
            if (index != null)
                foreach (IfcInfo info in index)
                {
                    if (string.IsNullOrEmpty(info.Category) || info.Excluded) continue;
                    string st = (FirstNonEmpty(info.Subtype, info.RawSubtype) ?? Checklist.NoSubtype).ToUpperInvariant();
                    var k = (info.Entity, st);
                    if (!keyCats.TryGetValue(k, out var set)) keyCats[k] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(info.Category);
                }

            foreach (JObj r in Applicable)
                foreach (RuleUse use in RuleUses(Checklist, r))
                {
                    string name = (use.Hit.Rule.Str("name") ?? "").Trim();
                    if (!output.TryGetValue(name, out var cats)) output[name] = cats = new HashSet<string>(StringComparer.Ordinal);
                    cats.UnionWith(categories.Resolve(use.Hit.Representation.Str("revit_category")));
                    string ent = use.Hit.Representation.Str("ifc_entity") ?? "";
                    foreach (string st in Checklist.RuleSubtypes(use.Hit.Rule, use.Hit.Representation))
                        if (keyCats.TryGetValue((ent, st.ToUpperInvariant()), out var kc)) cats.UnionWith(kc);
                }
            return output;
        }

        /// <summary>Names of the checklist components whose applicable rules use this parameter.</summary>
        public IReadOnlyList<string> ComponentsForParam(string name)
        {
            if (Checklist == null) return Array.Empty<string>();
            var output = new HashSet<string>(StringComparer.Ordinal);
            foreach (var d in _rules.Values)
                if (d.TryGetValue(name, out CxParam? p))
                    foreach (string rid in p.RuleIds)
                        output.Add(Checklist.Rules[rid].Component.Str("name") ?? "");
            return output.OrderBy(x => x, StringComparer.Ordinal).ToList();
        }

        private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v));
    }

    /// <summary>
    /// Revit category display names (lower case) to built-in category names, read from the
    /// model. Turns the checklist's "Areas / Parking" text into OST_ names.
    /// </summary>
    public sealed class CategoryNames
    {
        public CategoryNames(IDictionary<string, string> lowerNameToBic)
        {
            Map = new Dictionary<string, string>(lowerNameToBic, StringComparer.Ordinal);
            if (!Map.ContainsKey("project information")) Map["project information"] = "OST_ProjectInformation";
            if (!Map.ContainsKey("levels")) Map["levels"] = "OST_Levels";
        }

        public Dictionary<string, string> Map { get; }

        public HashSet<string> Resolve(string? text)
        {
            var output = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return output;
            foreach (string part in Regex.Split(text, "[/,]"))
                if (Map.TryGetValue(part.Trim().ToLowerInvariant(), out string? b)) output.Add(b);
            return output;
        }
    }
}
