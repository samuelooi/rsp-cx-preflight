using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// Carries out an <see cref="InjectionPlan"/>: loads the missing IFC-SG shared parameters with
    /// the GUID, type and group of the edition's SPT file, and binds them (and the parameters
    /// already loaded) to the categories RSP CX Mapping.xlsx needs. One transaction, so a single
    /// Undo takes it all back. Runs on Revit's API thread.
    /// </summary>
    internal static class ParameterInjector
    {
        public static InjectionResult Apply(Application app, Document doc, InjectionPlan plan)
        {
            var result = new InjectionResult();
            if (doc.IsReadOnly) { result.Error = "the model is read-only."; return result; }

            var bound = new Dictionary<string, (Definition Def, ElementBinding Binding)>(StringComparer.Ordinal);
            DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext())
                if (it.Key != null && it.Current is ElementBinding eb) bound[it.Key.Name] = (it.Key, eb);

            // Revit only creates shared parameters from a shared parameter file: write the definitions
            // to a temporary one, and put the user's own file back afterwards.
            string? userFile = app.SharedParametersFilename;
            string temp = Path.Combine(Path.GetTempPath(), "CxPreflight_" + Guid.NewGuid().ToString("N") + ".txt");
            DefinitionFile? defs = null;
            try
            {
                using (var t = new Transaction(doc, "CX Preflight: add IFC-SG parameters"))
                {
                    t.Start();
                    foreach (InjectionItem item in plan.Items)
                    {
                        try
                        {
                            CategorySet cats = Categories(doc, app, item, result);
                            if (cats.IsEmpty) continue;

                            if (bound.TryGetValue(item.Name, out var have))
                            {
                                int before = have.Binding.Categories.Size;
                                foreach (Category c in cats) have.Binding.Categories.Insert(c);
                                int added = have.Binding.Categories.Size - before;
                                if (added == 0) continue;
                                if (doc.ParameterBindings.ReInsert(have.Def, have.Binding))
                                {
                                    result.Extended.Add(item.Name);
                                    result.CategoriesBound += added;
                                }
                                else result.Skipped.Add(item.Name + ": Revit refused the new categories");
                                continue;
                            }

                            if (item.Guid == Guid.Empty || item.Spec.Length == 0)
                            {
                                result.Skipped.Add(item.Name + ": not in the SPT file");
                                continue;
                            }
                            defs ??= OpenTemporaryFile(app, temp);
                            ExternalDefinition def = Define(defs, item);
                            ElementBinding binding = item.IsInstance ? app.Create.NewInstanceBinding(cats) : app.Create.NewTypeBinding(cats);
                            ForgeTypeId group = item.GroupUnder.Length > 0 ? new ForgeTypeId(item.GroupUnder) : GroupTypeId.Ifc;
                            if (doc.ParameterBindings.Insert(def, binding, group))
                            {
                                result.Loaded.Add(item.Name);
                                result.CategoriesBound += cats.Size;
                                // K-22: a new CX instance parameter varies by group instance from the start.
                                if (item.IsInstance && SharedParameterElement.Lookup(doc, item.Guid)?.GetDefinition() is InternalDefinition nd)
                                    VaryByGroup(doc, nd, item.Name, result);
                            }
                            else result.Skipped.Add(item.Name + ": Revit refused the binding");
                        }
                        catch (Exception ex)
                        {
                            result.Skipped.Add(item.Name + ": " + ex.Message);
                        }
                    }
                    // K-22, A-07: switching on "vary by group instance" keeps every value.
                    foreach (string name in plan.VaryByGroup)
                    {
                        if (result.VaryByGroup.Contains(name)) continue;
                        if (FindBound(doc, name) is InternalDefinition vd) VaryByGroup(doc, vd, name, result);
                        else result.Skipped.Add(name + ": not bound, so it can't vary by group");
                    }
                    if (result.Loaded.Count + result.Extended.Count + result.VaryByGroup.Count > 0) t.Commit(); else t.RollBack();                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            finally
            {
                try { app.SharedParametersFilename = userFile ?? ""; } catch (Exception) { }
                try { File.Delete(temp); } catch (Exception) { }
            }
            return result;
        }

        private static void VaryByGroup(Document doc, InternalDefinition def, string name, InjectionResult result)
        {
            try
            {
                if (def.VariesAcrossGroups) return;
                def.SetAllowVaryBetweenGroups(doc, true);
                result.VaryByGroup.Add(name);
            }
            catch (Exception ex) when (IsRefusal(ex))
            {
                Refused(doc).Add(name);
                result.CannotVary.Add(name);
            }
            catch (Exception ex) { result.Skipped.Add(name + ": " + ex.Message); }
        }

        // Revit refuses "vary by group instance" for some instance parameters (an ArgumentException
        // naming allowVaryBetweenGroups), e.g. ones bound only to categories that can't be grouped.
        // Those can't differ between groups anyway, so K-22 doesn't flag them.
        private static bool IsRefusal(Exception ex) =>
            ex is ArgumentException || ex.GetType().Name == "ArgumentException" || ex.Message.Contains("allowVaryBetweenGroups");

        private static readonly Dictionary<string, HashSet<string>> RefusedByDoc = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, HashSet<string>> ProbedByDoc = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        private static HashSet<string> Refused(Document doc) => Cache(RefusedByDoc, doc);

        private static HashSet<string> Cache(Dictionary<string, HashSet<string>> map, Document doc)
        {
            string key = doc.PathName.Length > 0 ? doc.PathName : doc.Title;
            if (!map.TryGetValue(key, out HashSet<string>? set)) map[key] = set = new HashSet<string>(StringComparer.Ordinal);
            return set;
        }

        /// <summary>
        /// Of the named instance parameters, those Revit won't let vary by group. Asks Revit once per
        /// parameter and session, in a transaction that is rolled back (no change, no Undo entry).
        /// </summary>
        public static HashSet<string> CannotVary(Document doc, IReadOnlyCollection<string> names)
        {
            HashSet<string> refused = Refused(doc), probed = Cache(ProbedByDoc, doc);
            var todo = names.Where(n => !probed.Contains(n)).ToList();
            if (todo.Count > 0 && !doc.IsReadOnly && !doc.IsModifiable)
            {
                var defs = new Dictionary<string, InternalDefinition>(StringComparer.Ordinal);
                DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
                while (it.MoveNext())
                    if (it.Key is InternalDefinition d && it.Current is InstanceBinding && !defs.ContainsKey(d.Name)) defs[d.Name] = d;
                try
                {
                    using (var t = new Transaction(doc, "CX Preflight: check vary by group"))
                    {
                        t.Start();
                        foreach (string n in todo)
                        {
                            if (!defs.TryGetValue(n, out InternalDefinition? d)) continue;
                            try { d.SetAllowVaryBetweenGroups(doc, true); probed.Add(n); }
                            catch (Exception ex) when (IsRefusal(ex)) { refused.Add(n); probed.Add(n); }
                            catch (Exception) { /* unknown: ask again next run */ }
                        }
                        t.RollBack();
                    }
                }
                catch (Exception) { }
            }
            return new HashSet<string>(names.Where(refused.Contains), StringComparer.Ordinal);
        }

        private static Definition? FindBound(Document doc, string name)
        {
            DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext())
                if (it.Key != null && it.Key.Name == name && it.Current is InstanceBinding) return it.Key;
            return null;
        }

        private static CategorySet Categories(Document doc, Application app, InjectionItem item, InjectionResult result)
        {
            CategorySet set = app.Create.NewCategorySet();
            foreach (string name in item.Categories)
            {
                Category? c = Resolve(doc, name);
                string label = name.StartsWith("OST_", StringComparison.Ordinal) ? name.Substring(4) : name;
                if (c == null) result.Skipped.Add($"{item.Name}: no category {label} in this model");
                else if (!c.AllowsBoundParameters) result.Skipped.Add($"{item.Name}: {c.Name} can't take parameters");
                else set.Insert(c);
            }
            return set;
        }

        private static Category? Resolve(Document doc, string name)
        {
            if (name.StartsWith("OST_", StringComparison.Ordinal) && Enum.TryParse(name, out BuiltInCategory bic))
            {
                try { return Category.GetCategory(doc, bic); } catch (Exception) { return null; }
            }
            foreach (Category c in doc.Settings.Categories)
                if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }

        private static DefinitionFile OpenTemporaryFile(Application app, string path)
        {
            File.WriteAllText(path, "");
            app.SharedParametersFilename = path;
            return app.OpenSharedParameterFile() ?? throw new InvalidOperationException("Revit could not open a temporary shared parameter file.");
        }

        private static ExternalDefinition Define(DefinitionFile file, InjectionItem item)
        {
            string groupName = item.Group.Length > 0 ? item.Group : "IFC-SG";
            DefinitionGroup group = file.Groups.get_Item(groupName) ?? file.Groups.Create(groupName);
            var options = new ExternalDefinitionCreationOptions(item.Name, new ForgeTypeId(item.Spec))
            {
                GUID = item.Guid,
                Visible = true,
                UserModifiable = true,
            };
            return (ExternalDefinition)group.Definitions.Create(options);
        }
    }
}
