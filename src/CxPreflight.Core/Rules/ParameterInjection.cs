using System;
using System.Collections.Generic;
using System.Linq;

namespace CxPreflight.Core.Rules
{
    /// <summary>One parameter to load or extend.</summary>
    public sealed class InjectionItem
    {
        public string Name { get; set; } = "";
        /// <summary>True: already bound, only categories are added. False: loaded from the SPT definition.</summary>
        public bool Extend { get; set; }
        /// <summary>From the edition's SPT file; Guid.Empty when extending a parameter the SPT file doesn't have.</summary>
        public Guid Guid { get; set; }
        public string Group { get; set; } = "";
        public string Spec { get; set; } = "";
        public string GroupUnder { get; set; } = "";
        public bool IsInstance { get; set; } = true;
        /// <summary>Categories to bind (OST_ names).</summary>
        public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// What "Add missing parameters" will do: load the parameters the audit found missing, with
    /// the GUID, type and group from the edition's SPT file, and bind every audited parameter to
    /// the categories RSP CX Mapping.xlsx (and the model) needs. Built from an audit in Core;
    /// carried out in Revit by the add-in.
    /// </summary>
    public sealed class InjectionPlan
    {
        public string Edition { get; set; } = "";
        /// <summary>The model the audit read; the add-in refuses the plan for any other.</summary>
        public string DocumentTitle { get; set; } = "";
        public List<InjectionItem> Items { get; } = new List<InjectionItem>();
        /// <summary>Missing parameters the SPT file has no definition for (no GUID), so they can't be loaded.</summary>
        public List<string> NoDefinition { get; } = new List<string>();
        /// <summary>CX instance parameters to switch to "vary by group instance" (K-22, A-07). Switching on keeps every value.</summary>
        /// <summary>Why the button is off, e.g. the COP edition isn't known yet; null when it can run.</summary>
        public string? Blocked { get; set; }
        public List<string> VaryByGroup { get; } = new List<string>();

        public int ToLoad => Items.Count(i => !i.Extend);
        public int ToExtend => Items.Count(i => i.Extend);
        public bool IsEmpty => Items.Count == 0 && VaryByGroup.Count == 0;
        /// <summary>Parameters the button touches.</summary>
        public int Count => Items.Count + VaryByGroup.Count(n => !Items.Any(i => i.Name == n));

        public string Describe() =>
            IsEmpty ? "Nothing to add."
            : (Items.Count > 0
                ? $"Load {ToLoad} parameters and add categories to {ToExtend} more ({Items.Sum(i => i.Categories.Count)} category bindings in all)."
                : "")
              + (VaryByGroup.Count > 0 ? $" Set {VaryByGroup.Count} instance parameters to vary by group instance (values are kept)." : "")
              + (NoDefinition.Count > 0 ? $" Not in the SPT file, add by hand: {string.Join(", ", NoDefinition)}." : "");

        public static InjectionPlan From(ParameterAuditResult audit, ParameterCatalogue? catalogue, string edition)
        {
            var plan = new InjectionPlan { Edition = edition };
            foreach (AuditRow row in audit.Rows)
            {
                if (row.Status == AuditStatus.Pass || row.BuiltIn || row.AddCategories.Count == 0) continue;
                CatalogueParam? def = null;
                catalogue?.ByName.TryGetValue(row.Name, out def);
                bool extend = row.Status == AuditStatus.Warn;
                if (!extend && (def == null || def.Guid == Guid.Empty || def.Spec.Length == 0))
                {
                    plan.NoDefinition.Add(row.Name);
                    continue;
                }
                plan.Items.Add(new InjectionItem
                {
                    Name = row.Name,
                    Extend = extend,
                    Guid = def?.Guid ?? Guid.Empty,
                    Group = def?.Group ?? "",
                    Spec = def?.Spec ?? "",
                    GroupUnder = def?.GroupUnder ?? "",
                    // The SPT files bind everything as instance; the Excel's "Type" stays guidance.
                    IsInstance = def?.IsInstance ?? true,
                    Categories = row.AddCategories,
                });
            }
            return plan;
        }
    }

    /// <summary>What the add-in did with an <see cref="InjectionPlan"/>.</summary>
    public sealed class InjectionResult
    {
        public List<string> Loaded { get; } = new List<string>();
        public List<string> Extended { get; } = new List<string>();
        public int CategoriesBound { get; set; }
        public List<string> VaryByGroup { get; } = new List<string>();
        /// <summary>"Name: reason" for parameters or categories that couldn't be bound.</summary>
        public List<string> Skipped { get; } = new List<string>();
        public string? Error { get; set; }

        /// <summary>Instance parameters Revit won't let vary by group (e.g. bound only to categories that can't be grouped): nothing to do.</summary>
        public List<string> CannotVary { get; } = new List<string>();

        public string Describe()
        {
            if (Error != null) return "Parameters not added: " + Error;
            var parts = new List<string>();
            if (Loaded.Count > 0) parts.Add($"Loaded {Loaded.Count} parameters");
            if (Extended.Count > 0) parts.Add($"added categories to {Extended.Count}");
            if (VaryByGroup.Count > 0) parts.Add($"set {VaryByGroup.Count} to vary by group");
            string text = parts.Count > 0 ? string.Join(", ", parts) + "." : "Nothing changed.";
            if (CannotVary.Count > 0) text += $" {CannotVary.Count} can't vary by group in Revit: fine, left as they are.";
            if (Skipped.Count > 0) text += " Not done: " + string.Join("; ", Skipped.Take(5)) + (Skipped.Count > 5 ? $"; … ({Skipped.Count} in all)" : "") + ".";
            return text;
        }
    }
}
