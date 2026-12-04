using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using Autodesk.Revit.UI;
using CxPreflight.Core;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// The fixes and guided actions behind the Warnings tab and the Next step card (K-51). Each fix
    /// changes the model in one transaction (one Undo), skips elements someone else owns and says
    /// which, and only does what the knowledge base agrees (A-01 to A-13). Runs on Revit's API thread.
    /// </summary>
    internal static class Fixes
    {
        public static FixResult Apply(UIApplication app, Document doc, FixRequest r)
        {
            switch (r.Kind)
            {
                case FixKind.RepairParameters:
                    if (r.Plan == null) return FixResult.Info("Run the checks again: there is no parameter plan.");
                    InjectionResult ir = ParameterInjector.Apply(app.Application, doc, r.Plan);
                    return new FixResult { Changed = ir.Error == null && (ir.Loaded.Count + ir.Extended.Count + ir.VaryByGroup.Count + ir.CannotVary.Count) > 0, Message = ir.Describe() };
                case FixKind.CreateExportView: return CreateExportView(doc);
                case FixKind.FixExportView: return FixExportView(doc, r.Ids);
                case FixKind.ResetExportSettings: return ResetExportSettings(doc, r.Data.TryGetValue("setup", out string? s) ? s : "");
                case FixKind.RenameLevels: return RenameLevels(doc, r.Data);
                case FixKind.RepairGuids: return RepairGuids(doc, r.Ids);
                case FixKind.OpenLocation: return Post(app, PostableCommand.Location, "Set the site in Singapore and the project base point in SVY21.");
                case FixKind.OpenIfcExport:
                    return Post(app, PostableCommand.ExportIFC, r.Data.TryGetValue("message", out string? m) ? m : "Load the RSP setup, save it, and close without exporting.");
                case FixKind.ShowElements: return Show(app, doc, r.Ids);
                case FixKind.SyncOptional: return OptionalStore.Write(doc, r.Data.TryGetValue("optional", out string? k) ? k : "");
                case FixKind.OpenLink:
                    if (string.IsNullOrEmpty(r.Url)) return FixResult.Info("No link.");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(r.Url!) { UseShellExecute = true });
                    return FixResult.Info("Opened " + r.Url + " in the browser.");
                default:
                    return FixResult.Info("");
            }
        }

        internal static bool OwnedByOther(Document doc, ElementId id)
        {
            if (!doc.IsWorkshared) return false;
            try { return WorksharingUtils.GetCheckoutStatus(doc, id) == CheckoutStatus.OwnedByOtherUser; }
            catch (Exception) { return false; }
        }

        private static string Owners(Document doc, IEnumerable<ElementId> ids)
        {
            var names = ids.Select(id =>
            {
                try { return WorksharingUtils.GetWorksharingTooltipInfo(doc, id).Owner; } catch (Exception) { return ""; }
            }).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToList();
            return names.Count > 0 ? " (owned by " + string.Join(", ", names) + ")" : "";
        }

        private static FixResult Post(UIApplication app, PostableCommand cmd, string message)
        {
            try
            {
                app.PostCommand(RevitCommandId.LookupPostableCommandId(cmd));
                return FixResult.Info(message);
            }
            catch (Exception ex) { return FixResult.Info("Revit couldn't open the dialog: " + ex.Message); }
        }

        public static FixResult Show(UIApplication app, Document doc, IReadOnlyList<long> ids)
        {
            UIDocument? ui = app.ActiveUIDocument;
            if (ui == null || ids.Count == 0) return FixResult.Info("Nothing to show.");
            var list = ids.Select(i => new ElementId(i)).Where(i => doc.GetElement(i) != null).ToList();
            // Select only (K-56): the elements show in Properties, ready to edit; the view stays where it is.
            ui.Selection.SetElementIds(list);
            return FixResult.Info($"Selected {list.Count:N0} elements. Edit them in Properties.");
        }

        // â”€â”€ A-03: the 3D view "IFC" â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

        private static FixResult CreateExportView(Document doc)
        {
            if (ExportView.Pick(doc) != null) return FixResult.Info($"The model already has a 3D view named \"{ModelFacts.RequiredExportView}\".");
            ViewFamilyType? vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (vft == null) return FixResult.Info("The model has no 3D view type to create the view from.");
            using (var t = new Transaction(doc, "CX Preflight: create the IFC view"))
            {
                t.Start();
                View3D v = View3D.CreateIsometric(doc, vft.Id);
                v.Name = ModelFacts.RequiredExportView;
                string phase = SetLastPhase(doc, v);
                t.Commit();
                return new FixResult
                {
                    Changed = true,
                    Message = $"Created the 3D view \"{v.Name}\"" + (phase.Length > 0 ? $", phase {phase}" : "")
                              + ". Every category shows by default. Export from this view with the RSP setup.",
                };
            }
        }

        private static string SetLastPhase(Document doc, View v)
        {
            Phase? last = doc.Phases.Cast<Phase>().LastOrDefault();
            Parameter? p = v.get_Parameter(BuiltInParameter.VIEW_PHASE);
            if (last == null || p == null || p.IsReadOnly || p.AsElementId() == last.Id) return "";
            p.Set(last.Id);
            return last.Name;
        }

        // â”€â”€ A-08: CX categories on, hidden worksets shown, the phase. Never the section box. â”€â”€

        private static FixResult FixExportView(Document doc, IReadOnlyList<long> ids)
        {
            ExportView? ev = ExportView.Pick(doc);
            if (ev == null) return FixResult.Info($"There is no 3D view named \"{ModelFacts.RequiredExportView}\".");
            View3D view = ev.View;
            if (view.ViewTemplateId != ElementId.InvalidElementId)
            {
                string name = doc.GetElement(view.ViewTemplateId)?.Name ?? "";
                return FixResult.Info($"The view \"{view.Name}\" uses the view template \"{name}\", which controls what it shows. Change the template, or remove it from the view, then check again.");
            }

            var cats = new Dictionary<long, string>();
            var worksets = new HashSet<WorksetId>();
            bool laterPhase = false;
            WorksetDefaultVisibilitySettings? defaults = null;
            if (doc.IsWorkshared)
                try { defaults = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc); } catch (Exception) { }

            foreach (long id in ids)
            {
                Element? e = doc.GetElement(new ElementId(id));
                if (e == null) continue;
                string why = ev.Diagnose(doc, e);
                if (why == "Category hidden in the export view" && e.Category != null) cats[e.Category.Id.Value] = e.Category.Name;
                else if (why.StartsWith("Workset hidden", StringComparison.Ordinal)) worksets.Add(e.WorksetId);
                else if (why.StartsWith("Created in a later phase", StringComparison.Ordinal)) laterPhase = true;
            }

            var done = new List<string>();
            var skipped = new List<string>();
            using (var t = new Transaction(doc, "CX Preflight: fix the IFC view"))
            {
                t.Start();
                var shown = new List<string>();
                foreach (var kv in cats.OrderBy(kv => kv.Value, StringComparer.Ordinal))
                {
                    try
                    {
                        view.SetCategoryHidden(new ElementId(kv.Key), false);
                        shown.Add(kv.Value);
                    }
                    catch (Exception ex) { skipped.Add($"{kv.Value}: {ex.Message}"); }
                }
                if (shown.Count > 0) done.Add($"switched on {string.Join(", ", shown)}");

                var ws = new List<string>();
                WorksetTable table = doc.GetWorksetTable();
                foreach (WorksetId w in worksets)
                {
                    try
                    {
                        view.SetWorksetVisibility(w, WorksetVisibility.Visible);
                        ws.Add(table.GetWorkset(w)?.Name ?? w.IntegerValue.ToString(CultureInfo.InvariantCulture));
                    }
                    catch (Exception ex) { skipped.Add("workset: " + ex.Message); }
                }
                if (ws.Count > 0) done.Add($"showed the worksets {string.Join(", ", ws.OrderBy(x => x, StringComparer.Ordinal))}");

                if (laterPhase)
                {
                    string phase = SetLastPhase(doc, view);
                    if (phase.Length > 0) done.Add($"set the phase to {phase}");
                }

                if (done.Count > 0) t.Commit(); else t.RollBack();
            }
            string msg = done.Count > 0
                ? $"In \"{view.Name}\": " + string.Join("; ", done) + ". The section box is left as it is."
                : "Nothing to change in the view's categories, worksets or phase.";
            if (skipped.Count > 0) msg += " Not changed: " + string.Join("; ", skipped) + ".";
            return new FixResult { Changed = done.Count > 0, Message = msg };
        }

        // â”€â”€ A-02 with K-53: reset a saved setup, except the file paths â”€â”€â”€â”€â”€â”€â”€â”€â”€

        private static FixResult ResetExportSettings(Document doc, string setupName)
        {
            IDictionary<string, object?>? standard = ModelReader.Last?.Rules.ExportStandard;
            if (standard == null) return FixResult.Info("No RSP standard is loaded: run the checks first.");
            foreach (DataStorage ds in new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>())
            {
                foreach (Guid g in ds.GetEntitySchemaGuids())
                {
                    Schema? s = Schema.Lookup(g);
                    if (s == null || (s.SchemaName ?? "").IndexOf("ifc", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Entity ent;
                    try { ent = ds.GetEntity(s); } catch (Exception) { continue; }
                    foreach (Field f in s.ListFields())
                    {
                        FixResult? r = TryReset(doc, ds, ent, f, setupName, standard);
                        if (r != null) return r;
                    }
                }
            }
            return FixResult.Info($"The setup \"{setupName}\" couldn't be found, or is stored in the old format. Open the IFC export dialog, load the RSP setup and save it.");
        }

        private static FixResult? TryReset(Document doc, DataStorage ds, Entity ent, Field f, string name, IDictionary<string, object?> standard)
        {
            try
            {
                if (f.ContainerType == ContainerType.Simple && f.ValueType == typeof(string))
                {
                    var d = Parse(ent.Get<string>(f));
                    if (d == null || d.Str("Name") != name) return null;
                    var (reset, changed) = PreflightChecks.ResetToStandard(standard, d);
                    return Write(doc, ds, ent, () => ent.Set(f, MiniJson.Write(reset)), name, changed);
                }
                if (f.ContainerType == ContainerType.Map && f.KeyType == typeof(string) && f.ValueType == typeof(string))
                {
                    IDictionary<string, string> map = ent.Get<IDictionary<string, string>>(f);
                    if (map.ContainsKey("Name")) return null; // the old key/value format: guided only
                    foreach (var kv in map.ToList())
                    {
                        var d = Parse(kv.Value);
                        if (d == null || (d.Str("Name") ?? kv.Key) != name) continue;
                        var (reset, changed) = PreflightChecks.ResetToStandard(standard, d);
                        var copy = new Dictionary<string, string>(map) { [kv.Key] = MiniJson.Write(reset) };
                        return Write(doc, ds, ent, () => ent.Set<IDictionary<string, string>>(f, copy), name, changed);
                    }
                }
            }
            catch (Exception ex)
            {
                return FixResult.Info($"The setup \"{name}\" couldn't be changed ({ex.Message}). Open the IFC export dialog, load the RSP setup and save it.");
            }
            return null;
        }

        private static FixResult Write(Document doc, DataStorage ds, Entity ent, Action set, string name, List<string> changed)
        {
            if (changed.Count == 0) return FixResult.Info($"The setup \"{name}\" already matches the RSP standard.");
            if (OwnedByOther(doc, ds.Id)) return FixResult.Info($"The IFC export setups are owned by someone else{Owners(doc, new[] { ds.Id })}. Ask them to sync, then try again.");
            using (var t = new Transaction(doc, "CX Preflight: reset the IFC export setup"))
            {
                t.Start();
                set();
                ds.SetEntity(ent);
                t.Commit();
            }
            return new FixResult
            {
                Changed = true,
                Message = $"Reset {changed.Count} settings of \"{name}\". The property set path is unchanged.",
            };
        }

        private static IDictionary<string, object?>? Parse(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return MiniJson.Parse(text!).Obj(); } catch (FormatException) { return null; }
        }

        // â”€â”€ A-09: rename storeys the user confirmed (the level only) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

        private static FixResult RenameLevels(Document doc, IReadOnlyDictionary<string, string> names)
        {
            var done = new List<string>();
            var skipped = new List<string>();
            using (var t = new Transaction(doc, "CX Preflight: rename storeys"))
            {
                t.Start();
                foreach (var kv in names)
                {
                    if (!long.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) continue;
                    if (!(doc.GetElement(new ElementId(id)) is Level l)) continue;
                    string old = l.Name;
                    if (OwnedByOther(doc, l.Id)) { skipped.Add(old + Owners(doc, new[] { l.Id })); continue; }
                    try
                    {
                        l.Name = kv.Value;
                        done.Add($"{old} â†’ {kv.Value}");
                    }
                    catch (Exception ex) { skipped.Add($"{old}: {ex.Message}"); }
                }
                if (done.Count > 0) t.Commit(); else t.RollBack();
            }
            return new FixResult
            {
                Changed = done.Count > 0,
                Message = (done.Count > 0 ? $"Renamed {done.Count} levels: {string.Join("; ", done)}. Views keep their names." : "No level renamed.")
                          + (skipped.Count > 0 ? " Skipped: " + string.Join("; ", skipped) + "." : ""),
            };
        }

        // â”€â”€ A-11: copies get their own IfcGUID, the original keeps its own â”€â”€â”€â”€â”€

        private static FixResult RepairGuids(Document doc, IReadOnlyList<long> ids)
        {
            var groups = new Dictionary<string, List<Element>>(StringComparer.Ordinal);
            foreach (long i in ids)
            {
                Element? e = doc.GetElement(new ElementId(i));
                if (e == null) continue;
                string g = ModelFactsReader.Str(e, BuiltInParameter.IFC_GUID);
                if (g.Length == 0) continue;
                if (!groups.TryGetValue(g, out var list)) groups[g] = list = new List<Element>();
                list.Add(e);
            }

            int changed = 0;
            var skipped = new List<string>();
            using (var t = new Transaction(doc, "CX Preflight: repair duplicate IfcGUIDs"))
            {
                t.Start();
                foreach (var kv in groups)
                {
                    // The original is the element whose own export id gives the shared GUID; else the oldest.
                    Element original = kv.Value.FirstOrDefault(e => Own(doc, e) == kv.Key) ?? kv.Value.OrderBy(e => e.Id.Value).First();
                    foreach (Element e in kv.Value.Where(e => e.Id != original.Id))
                    {
                        if (OwnedByOther(doc, e.Id)) { skipped.Add(e.Id.Value + Owners(doc, new[] { e.Id })); continue; }
                        Parameter? p = e.get_Parameter(BuiltInParameter.IFC_GUID);
                        string? mine = Own(doc, e);
                        if (p == null || p.IsReadOnly || mine == null) { skipped.Add(e.Id.Value + ": the IfcGUID can't be written"); continue; }
                        p.Set(mine);
                        changed++;
                    }
                }
                if (changed > 0) t.Commit(); else t.RollBack();
            }
            return new FixResult
            {
                Changed = changed > 0,
                Message = $"Gave {changed:N0} copies their own IfcGUID; {groups.Count} originals keep theirs."
                          + (skipped.Count > 0 ? $" Skipped {skipped.Count}: " + string.Join("; ", skipped.Take(10)) + (skipped.Count > 10 ? "; â€¦" : "") + "." : ""),
            };
        }

        /// <summary>The IfcGUID the exporter gives this element when nothing is stored.</summary>
        private static string? Own(Document doc, Element e)
        {
            try { return IfcGuid.Compress(ExportUtils.GetExportId(doc, e.Id)); } catch (Exception) { return null; }
        }
    }
}
