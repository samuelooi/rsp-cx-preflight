using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using CxPreflight.Core;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// Inspect (the selected element's class and CX values, editable) and the A-04 pick-and-fill
    /// table (K-54). Reads the model the way the last run did. Runs on Revit's API thread.
    /// </summary>
    internal static class Inspector
    {
        private static readonly string[] Numeric = { "Length", "Area", "Volume", "Real", "Integer", "VolumetricFlowRate" };

        public static InspectResult Inspect(UIApplication app)
        {
            UIDocument? ui = app.ActiveUIDocument;
            var r = new InspectResult();
            if (ui == null) { r.Message = "Open a model."; return r; }
            Document doc = ui.Document;
            r.DocumentTitle = doc.Title;
            ICollection<ElementId> sel = ui.Selection.GetElementIds();
            r.SelectedCount = sel.Count;
            if (sel.Count == 0) { r.Message = "Select one element."; return r; }
            if (sel.Count > 1) { r.Message = $"{sel.Count} selected. Select one, or use Fill by type in Parameters."; return r; }
            LastRun? last = ModelReader.Last;
            if (last == null || last.Title != doc.Title) { r.Message = "Run the checks first."; return r; }

            Element? e = doc.GetElement(sel.First());
            if (e == null) { r.Message = "The selected element can't be read."; return r; }
            var resolver = new ModelFactsReader.Resolver(doc, last.Rules.Mapping);
            IfcInfo info = resolver.Info(e);
            Element? type = resolver.TypeOf(e);
            r.ElementId = e.Id.Value;
            r.Category = e.Category?.Name ?? "";
            r.Label = type is ElementType et ? (et.FamilyName.Length > 0 ? et.FamilyName + " : " + et.Name : et.Name) : e.Name;
            r.IfcClass = info.Entity;
            r.Subtype = info.Subtype ?? "";

            CxMapping cfg = last.Rules.Mapping;
            if (info.Excluded) r.ClassNote = "Not exported (Export to IFC = No).";
            else if (info.Entity.Length == 0) r.ClassNote = "No IFC class for this category.";
            else if (!cfg.Entities.Contains(info.Entity)) r.ClassNote = $"{info.Entity}: no CX values needed.";
            else if (string.IsNullOrEmpty(info.Subtype))
                r.ClassNote = info.RawSubtype.Length > 0
                    ? $"Subtype \"{info.RawSubtype}\" isn't valid for {info.Entity}."
                    : "No CX subtype: set the Predefined Type.";
            else r.ClassNote = info.Source.Length > 0 ? "From " + info.Source + "." : "";

            if (info.Excluded || string.IsNullOrEmpty(info.Subtype)) return r;
            foreach (CxParam p in last.Req.Required(info.Entity, info.Subtype))
            {
                Parameter? inst = e.LookupParameter(p.PropertyName);
                Parameter? onType = inst == null ? type?.LookupParameter(p.PropertyName) : null;
                ParamValue v = ModelFactsReader.Value(e, type, p.PropertyName);
                bool numeric = p.PropertyType != null && Array.IndexOf(Numeric, p.PropertyType) >= 0;
                var iv = new InspectValue
                {
                    Name = p.PropertyName,
                    State = v.State,
                    Value = v.State == "filled" ? v.Text ?? "" : "",
                    OnType = onType != null,
                    ReadOnly = (inst ?? onType)?.IsReadOnly ?? true,
                    Accepted = !numeric && p.PropertyType != "Boolean" ? cfg.Accepted(p) ?? Array.Empty<string>() : p.PropertyType == "Boolean" ? new[] { "TRUE", "FALSE" } : Array.Empty<string>(),
                    Agencies = string.Join(", ", p.Agency),
                    Hint = (p.PropertyType ?? "") + (string.IsNullOrEmpty(p.Unit) ? "" : " · " + p.Unit),
                };
                if (v.State == "filled")
                {
                    var (ok, expected) = PreflightChecks.Validate(cfg, p, v);
                    if (!ok) iv.Problem = "Expected " + expected;
                }
                r.Values.Add(iv);
            }
            return r;
        }

        public static string? SetValue(Document doc, long elementId, string name, string value, bool onType)
        {
            Element? e = doc.GetElement(new ElementId(elementId));
            if (e == null) return "The element no longer exists.";
            Element? target = onType ? doc.GetElement(e.GetTypeId()) : e;
            if (target == null) return "The element has no type.";
            if (Fixes.OwnedByOther(doc, target.Id)) return (onType ? "Its type" : "The element") + " is owned by someone else. Ask them to sync, then try again.";
            Parameter? p = target.LookupParameter(name);
            if (p == null) return $"{name} isn't on the {(onType ? "type" : "element")}: load the CX parameters first.";
            if (p.IsReadOnly) return $"{name} is read-only here.";
            using (var t = new Transaction(doc, "CX Preflight: set " + name))
            {
                t.Start();
                string? err = Write(p, value);
                if (err != null) { t.RollBack(); return err; }
                t.Commit();
            }
            return null;
        }

        /// <summary>Writes text into a parameter of any storage type; returns an error, or null.</summary>
        internal static string? Write(Parameter p, string value)
        {
            string v = value.Trim();
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String:
                        return p.Set(v) ? null : "Revit refused the value.";
                    case StorageType.Integer:
                        if (p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo)
                        {
                            string u = v.ToUpperInvariant();
                            if (v.Length == 0) return "Choose TRUE or FALSE.";
                            int yes = u == "TRUE" || u == "YES" || u == "1" ? 1 : u == "FALSE" || u == "NO" || u == "0" ? 0 : -1;
                            if (yes < 0) return "Choose TRUE or FALSE.";
                            return p.Set(yes) ? null : "Revit refused the value.";
                        }
                        if (!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i)) return "Type a whole number.";
                        return p.Set(i) ? null : "Revit refused the value.";
                    case StorageType.Double:
                        if (v.Length == 0) return "Type a number.";
                        // In the project's units, as the Properties palette takes it ("1200" mm, "1200 mm").
                        return p.SetValueString(v) ? null : "Type a number in the project's units.";
                    default:
                        return "This parameter can't be set from the panel.";
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        // ── A-04: fill one value on several types ─────────────────────────────

        public static TypeTable Types(Document doc, string entity, string subtype)
        {
            var table = new TypeTable { Entity = entity, Subtype = subtype };
            LastRun? last = ModelReader.Last;
            if (last == null || last.Title != doc.Title) { table.Message = "Run the checks first."; return table; }
            var resolver = new ModelFactsReader.Resolver(doc, last.Rules.Mapping);
            var counts = new Dictionary<long, (Element Type, int N)>();
            foreach (Element e in ModelFactsReader.CollectModelElements(doc))
            {
                IfcInfo info = resolver.Info(e);
                if (info.Excluded || info.Entity != entity || info.Subtype != subtype) continue;
                Element? t = resolver.TypeOf(e);
                if (t == null) continue;
                counts[t.Id.Value] = counts.TryGetValue(t.Id.Value, out var c) ? (c.Type, c.N + 1) : (t, 1);
            }
            if (counts.Count == 0) { table.Message = $"No family type exports as {entity}.{subtype}."; return table; }

            CxMapping cfg = last.Rules.Mapping;
            foreach (CxParam p in last.Req.Required(entity, subtype))
            {
                bool onTypes = counts.Values.Any(c => c.Type.LookupParameter(p.PropertyName) != null);
                if (!onTypes) { table.InstanceParameters.Add(p.PropertyName); continue; }
                bool numeric = p.PropertyType != null && Array.IndexOf(Numeric, p.PropertyType) >= 0;
                table.Columns.Add(new TypeColumn
                {
                    Name = p.PropertyName,
                    Accepted = p.PropertyType == "Boolean" ? new[] { "TRUE", "FALSE" } : !numeric ? cfg.Accepted(p) ?? Array.Empty<string>() : Array.Empty<string>(),
                    Hint = (p.PropertyType ?? "") + (string.IsNullOrEmpty(p.Unit) ? "" : " · " + p.Unit),
                });
            }
            foreach (var (t, n) in counts.Values.OrderBy(c => Label(c.Type), StringComparer.Ordinal))
            {
                var row = new TypeRow { TypeId = t.Id.Value, Label = Label(t), Instances = n };
                foreach (TypeColumn col in table.Columns)
                {
                    Parameter? p = t.LookupParameter(col.Name);
                    if (p == null) { row.Values[col.Name] = null; continue; }
                    ParamValue v = ModelFactsReader.Value(t, null, col.Name);
                    row.Values[col.Name] = v.State == "filled" ? v.Text ?? "" : "";
                }
                table.Rows.Add(row);
            }
            return table;
        }

        public static FixResult SetTypes(Document doc, IReadOnlyList<TypeEdit> edits)
        {
            int done = 0;
            var skipped = new List<string>();
            using (var t = new Transaction(doc, "CX Preflight: fill type values"))
            {
                t.Start();
                foreach (TypeEdit e in edits)
                {
                    Element? type = doc.GetElement(new ElementId(e.TypeId));
                    if (type == null) continue;
                    if (Fixes.OwnedByOther(doc, type.Id)) { skipped.Add(Label(type) + ": owned by someone else"); continue; }
                    Parameter? p = type.LookupParameter(e.Parameter);
                    if (p == null || p.IsReadOnly) { skipped.Add($"{Label(type)}: {e.Parameter} can't be edited"); continue; }
                    string? err = Write(p, e.Value);
                    if (err != null) { skipped.Add($"{Label(type)} {e.Parameter}: {err}"); continue; }
                    done++;
                }
                if (done > 0) t.Commit(); else t.RollBack();
            }
            return new FixResult
            {
                Changed = done > 0,
                Message = $"Saved {done} values." + (skipped.Count > 0 ? " Not saved: " + string.Join("; ", skipped.Take(6)) + (skipped.Count > 6 ? "; …" : "") + "." : ""),
            };
        }

        private static string Label(Element t) =>
            t is ElementType et && et.FamilyName.Length > 0 ? et.FamilyName + " : " + et.Name : t.Name;
    }
}
