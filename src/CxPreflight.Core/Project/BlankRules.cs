using System;
using System.Collections.Generic;
using System.Linq;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// K-49: "<see cref="Parameter"/> may be blank on <see cref="Entity"/> (<see cref="Subtype"/>) when
    /// <see cref="WhenSource"/> <see cref="WhenName"/> <see cref="WhenOp"/> <see cref="WhenValue"/>".
    /// Set by the BIM Lead in the cxproject file; blanks it accepts count as complete (K-50).
    /// </summary>
    public sealed class BlankRule
    {
        public string Id { get; set; } = "";
        public string Parameter { get; set; } = "";
        public string Entity { get; set; } = "";
        /// <summary>"" = any subtype of <see cref="Entity"/>.</summary>
        public string Subtype { get; set; } = "";
        /// <summary>"cx" (another CX value), "revit" (a Revit parameter), "class", "subtype" or "type" (Family : Type).</summary>
        public string WhenSource { get; set; } = "cx";
        /// <summary>The parameter name, for "cx" and "revit".</summary>
        public string WhenName { get; set; } = "";
        /// <summary>"is", "is not", "contains" or "starts with" (case-insensitive).</summary>
        public string WhenOp { get; set; } = "is";
        public string WhenValue { get; set; } = "";
        public string Reason { get; set; } = "";
        public string By { get; set; } = "";
        public string At { get; set; } = "";

        public static readonly IReadOnlyList<string> Sources = new[] { "cx", "revit", "class", "subtype", "type" };
        public static readonly IReadOnlyList<string> Ops = new[] { "is", "is not", "contains", "starts with" };

        /// <summary>What the rule says, in one line.</summary>
        public string Describe()
        {
            string what = WhenSource switch
            {
                "class" => "the IFC class",
                "subtype" => "the subtype",
                "type" => "the family type",
                "revit" => WhenName + " (Revit)",
                _ => WhenName,
            };
            return $"{Parameter} may be blank on {Entity}{(Subtype.Length > 0 ? "." + Subtype : "")} when {what} {WhenOp} \"{WhenValue}\"";
        }

        /// <summary>The name of the value the condition reads from the element, for the reader to collect; null for class/subtype/type.</summary>
        public string? ValueName => WhenSource == "cx" || WhenSource == "revit" ? WhenName : null;

        internal static BlankRule From(IDictionary<string, object?> o) => new BlankRule
        {
            Id = o.Str("id") ?? "",
            Parameter = o.Str("parameter") ?? "",
            Entity = o.Str("entity") ?? "",
            Subtype = o.Str("subtype") ?? "",
            WhenSource = Sources.Contains(o.Str("whenSource") ?? "") ? o.Str("whenSource")! : "cx",
            WhenName = o.Str("whenName") ?? "",
            WhenOp = Ops.Contains(o.Str("whenOp") ?? "") ? o.Str("whenOp")! : "is",
            WhenValue = o.Str("whenValue") ?? "",
            Reason = o.Str("reason") ?? "",
            By = o.Str("by") ?? "",
            At = o.Str("at") ?? "",
        };

        internal IDictionary<string, object?> ToJson() => new Dictionary<string, object?>
        {
            ["id"] = Id,
            ["parameter"] = Parameter,
            ["entity"] = Entity,
            ["subtype"] = Subtype,
            ["whenSource"] = WhenSource,
            ["whenName"] = WhenName,
            ["whenOp"] = WhenOp,
            ["whenValue"] = WhenValue,
            ["reason"] = Reason,
            ["by"] = By,
            ["at"] = At,
        };
    }

    /// <summary>The K-49 guards, and which rule (if any) accepts a blank.</summary>
    public static class BlankRules
    {
        /// <summary>K-49: measurable numbers come from geometry and are never accepted blank.</summary>
        public static readonly IReadOnlyCollection<string> Measurable =
            new HashSet<string>(new[] { "Length", "Width", "Thickness", "NumberOfRiser", "TreadLength" }, StringComparer.Ordinal);

        /// <summary>Why the rule can't be saved, or null. <paramref name="mandatory"/>: parameters that can't get a rule (K-49).</summary>
        public static string? Problem(BlankRule r, ICollection<string> mandatory)
        {
            if (r.Parameter.Length == 0) return "Choose the parameter.";
            if (r.Entity.Length == 0) return "Choose the IFC class.";
            if (Measurable.Contains(r.Parameter)) return $"{r.Parameter} is measured from the geometry: it can't be accepted blank.";
            if (mandatory.Contains(r.Parameter)) return $"{r.Parameter} is mandatory: it can't get a rule.";
            if ((r.WhenSource == "cx" || r.WhenSource == "revit") && r.WhenName.Length == 0) return "Choose the value the rule depends on.";
            if (r.WhenSource == "cx" && r.WhenName == r.Parameter) return "A rule can't depend on the parameter it accepts blank.";
            if (r.WhenValue.Trim().Length == 0) return "Type the value the condition compares with.";
            return null;
        }

        /// <summary>
        /// The first rule that accepts <paramref name="parameter"/> blank on this element, or null.
        /// A rule never accepts a blank when its own deciding value is blank (K-49).
        /// </summary>
        public static BlankRule? Accepting(IEnumerable<BlankRule> rules, ElementRecord e, string parameter)
        {
            foreach (BlankRule r in rules)
            {
                if (r.Parameter != parameter || r.Entity != e.Info.Entity) continue;
                if (r.Subtype.Length > 0 && r.Subtype != e.Info.Subtype) continue;
                if (Measurable.Contains(parameter)) continue;
                string? have = r.WhenSource switch
                {
                    "class" => e.Info.Entity,
                    "subtype" => e.Info.Subtype,
                    "type" => e.Label,
                    _ => e.Values.TryGetValue(r.WhenName, out ParamValue? v) && v.State == "filled" ? v.Text
                       : e.Extra.TryGetValue(r.WhenName, out string? x) ? x : null,
                };
                if (string.IsNullOrWhiteSpace(have)) continue;
                if (Holds(r.WhenOp, have!.Trim(), r.WhenValue.Trim())) return r;
            }
            return null;
        }

        private static bool Holds(string op, string have, string want) => op switch
        {
            "is not" => !string.Equals(have, want, StringComparison.OrdinalIgnoreCase),
            "contains" => have.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0,
            "starts with" => have.StartsWith(want, StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(have, want, StringComparison.OrdinalIgnoreCase),
        };
    }
}
