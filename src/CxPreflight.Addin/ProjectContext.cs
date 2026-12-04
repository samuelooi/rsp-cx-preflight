using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using CxPreflight.Core.Project;

namespace CxPreflight.Addin
{
    /// <summary>
    /// The project a model belongs to, read at the start of a run: the .cxproject folder linked on
    /// this PC or found above the model, its project.json, the model's entry, and the policy
    /// (optional parameters, blank rules) the run applies. Never fails a run: a broken or missing
    /// project just means the model is checked on its own.
    /// </summary>
    internal sealed class ProjectContext
    {
        public string? Root { get; private set; }
        public CxProject? Project { get; private set; }
        public ProjectFile? File { get; private set; }
        public ProjectPolicy Policy { get; private set; } = ProjectPolicy.None;
        public string? Error { get; private set; }

        public static ProjectContext Load(Document doc)
        {
            var c = new ProjectContext();
            try
            {
                c.Root = ProjectLinks.Resolve(doc.Title, ModelFactsReader.CentralOrPath(doc));
                if (c.Root == null) return c;
                c.Project = ProjectStore.Load(c.Root);
                c.File = c.Project.FindFile(doc.Title);
                if (c.File != null) c.Policy = ProjectPolicy.From(c.Project, OptionalStore.Read(doc));
            }
            catch (Exception ex)
            {
                c.Error = "The project file couldn't be read: " + ex.Message;
                c.Project = null;
                c.File = null;
            }
            return c;
        }

        /// <summary>A-06, K-40: the open model and its Revit links, with their evidence for the role.</summary>
        public static List<FileEvidence> Scan(Document doc)
        {
            var list = new List<FileEvidence> { Evidence(doc, doc.Title, ModelFactsReader.CentralOrPath(doc), false) };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Core.Rules.FileSettingsStore.ModelKey(doc.Title) };
            foreach (RevitLinkType t in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>())
            {
                string name = t.Name;
                int colon = name.IndexOf(" : ", StringComparison.Ordinal);
                if (colon > 0) name = name.Substring(0, colon);
                if (!seen.Add(Core.Rules.FileSettingsStore.ModelKey(name))) continue;
                Document? linked = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .Where(i => i.GetTypeId() == t.Id).Select(i => { try { return i.GetLinkDocument(); } catch (Exception) { return null; } })
                    .FirstOrDefault(d => d != null);
                string path = "";
                try
                {
                    ExternalFileReference? r = t.GetExternalFileReference();
                    if (r != null) path = ModelPathUtils.ConvertModelPathToUserVisiblePath(r.GetAbsolutePath());
                }
                catch (Exception) { }
                list.Add(linked != null ? Evidence(linked, name, path, true) : new FileEvidence { Name = name, Path = path, IsLink = true, Loaded = false });
            }
            return list;
        }

        private static FileEvidence Evidence(Document d, string name, string path, bool link)
        {
            var e = new FileEvidence { Name = name, Path = path, IsLink = link };
            try
            {
                e.HasIfcView = new FilteredElementCollector(d).OfClass(typeof(View3D)).Cast<View3D>()
                    .Any(v => !v.IsTemplate && string.Equals(v.Name.Trim(), Core.Checks.ModelFacts.RequiredExportView, StringComparison.OrdinalIgnoreCase));
                var m = new Core.Checks.ModelFacts();
                ModelFactsReader.ReadExportSetupsFor(d, m);
                e.HasRspSetup = m.ExportSetups.Keys.Any(k => k.IndexOf("RSP", StringComparison.OrdinalIgnoreCase) >= 0);
                e.StoredIfcGuids = new FilteredElementCollector(d).WhereElementIsNotElementType()
                    .Count(x => !string.IsNullOrEmpty(x.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString()));
                e.BuildingStoreys = new FilteredElementCollector(d).OfClass(typeof(Level)).Cast<Level>()
                    .Count(l => l.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() == 1);
            }
            catch (Exception) { }
            return e;
        }
    }
}
