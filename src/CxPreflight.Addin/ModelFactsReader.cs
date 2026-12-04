using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;
using ElementRecord = CxPreflight.Core.Checks.ElementRecord;

namespace CxPreflight.Addin
{
    /// <summary>What the parameter audit reads from the model.</summary>
    internal sealed class ParameterInputs
    {
        public List<ParameterBinding> Bindings { get; } = new List<ParameterBinding>();
        public Dictionary<string, string> CategoryNames { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>checklist.collect_elements resolved: the audit's index.</summary>
        public List<IfcInfo> Index { get; } = new List<IfcInfo>();
        public string? LogJson { get; set; }
        public ProjectSetup Setup { get; set; } = new ProjectSetup();
    }

    /// <summary>
    /// Reads everything the checks need, on Revit's API thread, in one pass over the model.
    /// Each element's IFC class is resolved once and shared by the audit and the checks, and
    /// parameter values are read only for the names that element must carry. Each method names
    /// the pyRevit cxfd call it mirrors, so the parity dumps can compare the two.
    /// </summary>
    internal static class ModelFactsReader
    {
        /// <summary>Schema of the pyRevit project log (cxfd/projlog.py), read-only here.</summary>
        private static readonly Guid ProjectLogSchema = new Guid("7c3b6f0e-2a91-4d5e-b8c4-51e9a0d3f6a2");

        /// <summary>The cheap reads that decide the file's edition and disciplines, before the full read.</summary>
        public static (List<ParameterBinding> Bindings, ProjectSetup Setup) ReadScopeInputs(Document doc)
        {
            var b = new List<ParameterBinding>();
            ReadBindings(doc, b);
            return (b, ProjectSetup.FromLogJson(ReadProjectLog(doc)));
        }

        /// <param name="disciplines">The file's disciplines (null: as the pyRevit project log says, for parity runs).</param>
        /// <param name="extraNames">K-49: values the project's blank rules depend on, read as text into <see cref="ElementRecord.Extra"/>.</param>
        public static (ModelFacts Facts, ParameterInputs Audit, Requirements Req) Read(Document doc, Ruleset rules, IReadOnlyList<string>? disciplines = null,
            IReadOnlyCollection<string>? extraNames = null)
        {
            var x = new ParameterInputs();
            ReadBindings(doc, x.Bindings);
            ReadCategoryNames(doc, x.CategoryNames);
            x.LogJson = ReadProjectLog(doc);
            x.Setup = ProjectSetup.FromLogJson(x.LogJson);
            if (disciplines != null) x.Setup.Disciplines = disciplines;
            var req = new Requirements(rules.Mapping, rules.Checklist, x.Setup);
            var cats = new CategoryNames(x.CategoryNames);

            var resolver = new Resolver(doc, rules.Mapping);

            // The audit's index: categories the checklist can use (as the pyRevit Setup window).
            IEnumerable<Element> auditElements = rules.Checklist != null ? CollectForChecklist(doc, rules.Checklist, cats) : CollectModelElements(doc);
            foreach (Element e in auditElements) x.Index.Add(resolver.Info(e));

            // The checks' index: every model element the exporter could write (as the pyRevit gate).
            var m = new ModelFacts { Title = doc.Title, PathName = CentralOrPath(doc) };
            foreach (var kv in x.Setup.NotRequired) m.NotRequired[kv.Key] = kv.Value;
            ExportView? view = ExportView.Pick(doc);
            m.ExportViewName = view?.View.Name;
            if (view == null) m.ExportViewCandidates.AddRange(ExportView.Candidates(doc));
            var labels = new Dictionary<long, string>();

            foreach (Element e in CollectModelElements(doc))
            {
                IfcInfo info = resolver.Info(e);
                var r = new ElementRecord
                {
                    Id = e.Id.Value,
                    UniqueId = e.UniqueId,
                    Info = info,
                    CategoryName = e.Category?.Name ?? "",
                    Label = Label(doc, e, labels),
                    LevelId = e.LevelId != null && e.LevelId != ElementId.InvalidElementId ? e.LevelId.Value : (long?)null,
                    IsInPlace = e is FamilyInstance fi && SafeInPlace(fi),
                    IfcGuid = info.Excluded ? "" : Str(e, BuiltInParameter.IFC_GUID),
                };
                if (!info.Excluded) r.ExportGuid = r.IfcGuid.Length > 0 ? r.IfcGuid : ExportGuidOf(doc, e.Id);
                if (view != null && !info.Excluded && !(info.Category == "OST_Rooms" || info.Category == "OST_Areas" || info.Category == "OST_MEPSpaces"))
                {
                    r.VisibleInExportView = view.Visible.Contains(r.Id);
                    if (r.VisibleInExportView == false)
                    {
                        r.HiddenReason = view.Diagnose(doc, e);
                        if (r.HiddenReason == ExportView.CatchAll) r.HiddenDetail = view.Pinpoint(doc, e);
                    }
                }
                if (!info.Excluded && rules.Mapping.Entities.Contains(info.Entity) && !string.IsNullOrEmpty(info.Subtype))
                {
                    Element? type = resolver.TypeOf(e);
                    foreach (CxParam p in req.Required(info.Entity, info.Subtype))
                        if (!r.Values.ContainsKey(p.PropertyName)) r.Values[p.PropertyName] = Value(e, type, p.PropertyName);
                    // K-49: what the blank rules decide on.
                    if (extraNames != null)
                        foreach (string n in extraNames)
                        {
                            if (r.Values.ContainsKey(n)) continue;
                            ParamValue v = Value(e, type, n);
                            if (v.State == "filled" && v.Text != null) r.Extra[n] = v.Text;
                        }
                }
                m.Elements.Add(r);
            }

            ReadLevels(doc, m);
            ReadProjectGuids(doc, m);
            ReadSpatial(doc, m);
            ReadTypeGuids(doc, m);
            ReadCoordinates(doc, m);
            ReadExportSetups(doc, m);
            ReadVersions(doc, m);
            return (m, x, req);
        }

        // ── Revit and IFC exporter versions (K-15, K-16) ───────────────────────

        private static readonly string[] ExporterAssemblies = { "Revit.IFC.Export", "IFCExporterUIOverride" };

        private static void ReadVersions(Document doc, ModelFacts m)
        {
            try
            {
                m.RevitVersion = doc.Application.VersionNumber ?? "";
                m.RevitBuild = doc.Application.VersionBuild ?? "";
            }
            catch (Exception) { }
            (m.ExporterVersion, m.ExporterSource) = ExporterVersion(m.RevitVersion);
        }

        /// <summary>
        /// The exporter Revit uses: a loaded exporter assembly first, else the Autodesk app bundle
        /// (it overrides the built-in one), else the exporter that ships in Revit's AddIns folder.
        /// </summary>
        internal static (string? Version, string Source) ExporterVersion(string revitVersion)
        {
            string? best = null, source = "";
            foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (Array.IndexOf(ExporterAssemblies, a.GetName().Name) < 0 || a.IsDynamic || string.IsNullOrEmpty(a.Location)) continue;
                    string? v = System.Diagnostics.FileVersionInfo.GetVersionInfo(a.Location).FileVersion;
                    if (!string.IsNullOrEmpty(v) && (best == null || VersionRules.Compare(v!, best) > 0)) { best = v; source = a.Location; }
                }
                catch (Exception) { }
            }
            if (best != null) return (best, source);

            var candidates = new List<string>();
            if (revitVersion.Length > 0)
                candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "Autodesk", "ApplicationPlugins", "IFC " + revitVersion + ".bundle", "Contents", revitVersion, "Revit.IFC.Export.dll"));
            try
            {
                string? exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (exe != null) candidates.Add(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(exe) ?? "", "AddIns", "IFCExporterUI", "Revit.IFC.Export.dll"));
            }
            catch (Exception) { }
            foreach (string p in candidates)
            {
                try
                {
                    if (!System.IO.File.Exists(p)) continue;
                    string? v = System.Diagnostics.FileVersionInfo.GetVersionInfo(p).FileVersion;
                    if (!string.IsNullOrEmpty(v)) return (v, p);
                }
                catch (Exception) { }
            }
            return (null, "");
        }

        public static string BicName(Category? c)
        {
            if (c == null) return "";
            long n = c.Id.Value;
            return n < 0 ? ((BuiltInCategory)(int)n).ToString() : "";
        }

        // ── IFC class, resolved once per element ────────────────────────────────

        internal sealed class Resolver
        {
            private sealed class TypeFacts
            {
                public string ExportAs = "";
                public string? ExportFlag;
                public string Predefined = "";
                public readonly Dictionary<string, string> ObjectType = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            private readonly Document _doc;
            private readonly CxMapping _mapping;
            private readonly Dictionary<long, IfcInfo> _infos = new Dictionary<long, IfcInfo>();
            private readonly Dictionary<long, (Element? Type, TypeFacts? Facts)> _types = new Dictionary<long, (Element?, TypeFacts?)>();

            public Resolver(Document doc, CxMapping mapping)
            {
                _doc = doc;
                _mapping = mapping;
            }

            public Element? TypeOf(Element e) => Type(e).Type;

            private (Element? Type, TypeFacts? Facts) Type(Element e)
            {
                ElementId tid = e.GetTypeId();
                long key = tid?.Value ?? -1;
                if (_types.TryGetValue(key, out var hit)) return hit;
                Element? t = tid != null && tid != ElementId.InvalidElementId ? _doc.GetElement(tid) : null;
                TypeFacts? tf = null;
                if (t != null)
                {
                    tf = new TypeFacts
                    {
                        ExportAs = Str(t, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE_AS),
                        ExportFlag = Flag(t, BuiltInParameter.IFC_EXPORT_ELEMENT_TYPE),
                        Predefined = Str(t, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE_TYPE),
                    };
                    foreach (string n in IfcClass.ObjectTypeParamNames)
                        if (ObjectTypeValue(t, n) is string v) tf.ObjectType[n] = v;
                }
                return _types[key] = (t, tf);
            }

            /// <summary>ifcclass.resolve</summary>
            public IfcInfo Info(Element e)
            {
                long id = e.Id.Value;
                if (_infos.TryGetValue(id, out IfcInfo? cached)) return cached;
                TypeFacts? tf = Type(e).Facts;
                var objectTypes = new List<string>();
                foreach (string n in IfcClass.ObjectTypeParamNames)
                {
                    if (ObjectTypeValue(e, n) is string v) objectTypes.Add(v);
                    if (tf != null && tf.ObjectType.TryGetValue(n, out string? tv)) objectTypes.Add(tv);
                }
                var facts = new ElementFacts
                {
                    Category = BicName(e.Category),
                    InstanceExportAs = Str(e, BuiltInParameter.IFC_EXPORT_ELEMENT_AS),
                    TypeExportAs = tf?.ExportAs ?? "",
                    InstanceExportFlag = Flag(e, BuiltInParameter.IFC_EXPORT_ELEMENT),
                    TypeExportFlag = tf?.ExportFlag,
                    ObjectTypeValues = objectTypes,
                    InstancePredefined = Str(e, BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE),
                    TypePredefined = tf?.Predefined ?? "",
                };
                return _infos[id] = IfcClass.Resolve(facts, _mapping);
            }
        }

        // ── Parameters ──────────────────────────────────────────────────────────

        /// <summary>params.project_bindings</summary>
        private static void ReadBindings(Document doc, List<ParameterBinding> output)
        {
            DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
            it.Reset();
            while (it.MoveNext())
            {
                Definition d = it.Key;
                var cats = new List<string>();
                if (it.Current is ElementBinding eb)
                {
                    try
                    {
                        foreach (Category c in eb.Categories)
                        {
                            string n = BicName(c);
                            cats.Add(n.Length > 0 ? n : c.Name);
                        }
                    }
                    catch (Exception) { /* as pyRevit: an unreadable category set counts as none */ }
                }
                SharedParameterElement? sp = d is InternalDefinition idef ? doc.GetElement(idef.Id) as SharedParameterElement : null;
                bool? varies = null;
                try { if (d is InternalDefinition vd) varies = vd.VariesAcrossGroups; } catch (Exception) { }
                output.Add(new ParameterBinding(d.Name, it.Current is InstanceBinding, cats, sp != null, sp?.GuidValue) { VariesByGroup = varies });
            }
        }

        /// <summary>revitutil.find_param + param_state</summary>
        internal static ParamValue Value(Element e, Element? type, string name)
        {
            Parameter? p = e.LookupParameter(name) ?? type?.LookupParameter(name);
            if (p == null) return ParamValue.Unbound;
            var v = new ParamValue { State = "blank" };
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String: v.Storage = ParamStorage.String; break;
                    case StorageType.Integer: v.Storage = ParamStorage.Integer; break;
                    case StorageType.Double: v.Storage = ParamStorage.Double; break;
                    case StorageType.ElementId: v.Storage = ParamStorage.ElementId; break;
                }
                v.IsYesNo = v.Storage == ParamStorage.Integer && p.Definition.GetDataType() == SpecTypeId.Boolean.YesNo;
                if (!p.HasValue) return v;
                switch (p.StorageType)
                {
                    case StorageType.String:
                        string? s = p.AsString();
                        if (s == null || s.Trim().Length == 0) return v;
                        v.State = "filled";
                        v.Text = s.Trim();
                        break;
                    case StorageType.Integer:
                        int i = p.AsInteger();
                        v.State = "filled";
                        v.Number = i;
                        v.Text = v.IsYesNo ? (i == 1 ? "TRUE" : "FALSE") : Py.I(i);
                        break;
                    case StorageType.Double:
                        double d = p.AsDouble();
                        v.State = "filled";
                        v.Number = d;
                        string? vs = p.AsValueString();
                        v.Text = string.IsNullOrEmpty(vs) ? Py.FloatStr(d) : vs;
                        break;
                    case StorageType.ElementId:
                        ElementId id = p.AsElementId();
                        if (id == null || id == ElementId.InvalidElementId) return v;
                        v.State = "filled";
                        string? ids = p.AsValueString();
                        v.Text = string.IsNullOrEmpty(ids) ? Py.I(id.Value) : ids;
                        break;
                }
            }
            catch (Exception) { /* unreadable: leave as blank */ }
            return v;
        }

        // ── Categories, project log ─────────────────────────────────────────────

        /// <summary>checklist.revit_categories' name table: top-level categories, lower-case name -> OST_ name.</summary>
        private static void ReadCategoryNames(Document doc, Dictionary<string, string> output)
        {
            foreach (Category c in doc.Settings.Categories)
            {
                string n = BicName(c);
                if (n.Length > 0) output[c.Name.ToLowerInvariant()] = n;
            }
        }

        /// <summary>projlog.read: the JSON on Project Information, or null when there is none.</summary>
        private static string? ReadProjectLog(Document doc)
        {
            try
            {
                Schema? s = Schema.Lookup(ProjectLogSchema);
                if (s == null) return null;
                Entity ent = doc.ProjectInformation.GetEntity(s);
                if (ent == null || !ent.IsValid()) return null;
                return ent.Get<string>("Json");
            }
            catch (Exception)
            {
                return null; // pyRevit falls back to an empty log too
            }
        }

        // ── Element collection ──────────────────────────────────────────────────

        /// <summary>checklist.collect_elements: only categories the checklist can use.</summary>
        private static IEnumerable<Element> CollectForChecklist(Document doc, Checklist cl, CategoryNames names)
        {
            var bics = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in cl.Components)
                foreach (var rep in c.Objs("representations"))
                    bics.UnionWith(names.Resolve(rep.Str("revit_category")));
            var ents = new HashSet<string>(cl.Subtypes.Keys, StringComparer.Ordinal);
            bics.UnionWith(IfcClass.CategoryDefaults.Where(kv => ents.Contains(kv.Value)).Select(kv => kv.Key));
            bics.Add("OST_GenericModel");
            bics.Add("OST_SpecialityEquipment"); // anything can be exported as anything
            bics.Remove("OST_ProjectInformation");
            bics.Remove("OST_Levels");

            var list = new List<BuiltInCategory>();
            foreach (string b in bics.OrderBy(b => b, StringComparer.Ordinal))
                if (Enum.TryParse(b, out BuiltInCategory v)) list.Add(v);
            if (list.Count == 0) return Array.Empty<Element>();

            return new FilteredElementCollector(doc)
                .WherePasses(new ElementMulticategoryFilter(list))
                .WhereElementIsNotElementType()
                .Where(e => !e.ViewSpecific)
                .ToList();
        }

        /// <summary>revitutil.collect_model_elements</summary>
        internal static IEnumerable<Element> CollectModelElements(Document doc)
        {
            var known = new HashSet<string>(IfcClass.CategoryDefaults.Keys, StringComparer.Ordinal);
            var output = new List<Element>();
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                Category? cat = e.Category;
                if (cat == null) continue;
                try { if (cat.CategoryType != CategoryType.Model) continue; } catch (Exception) { continue; }
                if (e.ViewSpecific) continue;
                string n = BicName(cat);
                if (SkipCategories.Contains(n) || e is ImportInstance || e is View) continue;
                if (!known.Contains(n) && n != "OST_Rooms" && n != "OST_Areas" && n != "OST_MEPSpaces")
                {
                    BoundingBoxXYZ? bb;
                    try { bb = e.get_BoundingBox(null); } catch (Exception) { continue; }
                    if (bb == null) continue;
                }
                output.Add(e);
            }
            return output;
        }

        /// <summary>checks._Labels: "Family : Type" cached per type id (including -1 for "no type", as pyRevit).</summary>
        private static string Label(Document doc, Element e, Dictionary<long, string> cache)
        {
            ElementId tid = e.GetTypeId();
            long k = tid?.Value ?? -1;
            if (cache.TryGetValue(k, out string? hit)) return hit;
            string label = "";
            try
            {
                Element? t = tid != null && tid != ElementId.InvalidElementId ? doc.GetElement(tid) : null;
                if (t != null)
                {
                    string fam = (t as ElementType)?.FamilyName ?? "";
                    string name = t.Name ?? "";
                    label = fam.Length > 0 ? fam + " : " + name : name;
                }
                else label = e.Name ?? "";
            }
            catch (Exception) { label = ""; }
            if (label.Length == 0) label = e.Category?.Name ?? "";
            return cache[k] = label;
        }

        private static bool SafeInPlace(FamilyInstance fi)
        {
            try { return fi.Symbol?.Family?.IsInPlace == true; } catch (Exception) { return false; }
        }

        // ── Levels, rooms, areas, types, coordinates ────────────────────────────

        private static void ReadLevels(Document doc, ModelFacts m)
        {
            foreach (Level l in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>())
                m.Levels.Add(new LevelFact
                {
                    Id = l.Id.Value,
                    Name = l.Name,
                    Elevation = l.Elevation,
                    ProjectElevationMm = UnitUtils.ConvertFromInternalUnits(l.ProjectElevation, UnitTypeId.Millimeters),
                    IsBuildingStory = l.get_Parameter(BuiltInParameter.LEVEL_IS_BUILDING_STORY)?.AsInteger() == 1,
                    Guid = Str(l, BuiltInParameter.IFC_GUID) is string g && g.Length > 0 ? g : ExportGuidOf(doc, l.Id),
                });
        }

        // ── Model identity (CX Radar's model-id.js) ────────────────────────────

        /// <summary>The GlobalId the exporter gives an element with no stored IfcGUID: its export id, compressed.</summary>
        internal static string ExportGuidOf(Document doc, ElementId id)
        {
            try { return CxPreflight.Core.IfcGuid.Compress(ExportUtils.GetExportId(doc, id)); }
            catch (Exception) { return ""; }
        }

        /// <summary>IfcProject, IfcSite and IfcBuilding GlobalIds the last export stored on Project Information.</summary>
        private static void ReadProjectGuids(Document doc, ModelFacts m)
        {
            ProjectInfo? pi = doc.ProjectInformation;
            if (pi == null) return;
            m.ProjectGuid = Str(pi, BuiltInParameter.IFC_PROJECT_GUID);
            m.SiteGuid = Str(pi, BuiltInParameter.IFC_SITE_GUID);
            m.BuildingGuid = Str(pi, BuiltInParameter.IFC_BUILDING_GUID);
        }

        /// <summary>The central model's path for a local copy, else the model's own path ("" when never saved).</summary>
        internal static string CentralOrPath(Document doc)
        {
            try
            {
                if (doc.IsWorkshared)
                {
                    ModelPath? central = doc.GetWorksharingCentralModelPath();
                    if (central != null) return ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
            }
            catch (Exception) { }
            return doc.PathName ?? "";
        }

        /// <summary>The inputs of checks.rooms_check.</summary>
        private static void ReadSpatial(Document doc, ModelFacts m)
        {
            foreach (Element e in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType())
            {
                if (!(e is SpatialElement r)) continue;
                m.Rooms.Add(new SpatialFact
                {
                    Id = r.Id.Value,
                    Placed = r.Location != null,
                    Area = r.Location != null ? r.Area : 0,
                    Name = Str(r, BuiltInParameter.ROOM_NAME),
                    Number = Str(r, BuiltInParameter.ROOM_NUMBER),
                    LevelId = r.LevelId?.Value ?? -1,
                });
            }
            foreach (Element e in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Areas).WhereElementIsNotElementType())
            {
                if (!(e is Area a)) continue;
                string scheme;
                try { scheme = a.AreaScheme?.Name ?? "?"; } catch (Exception) { scheme = "?"; }
                m.Areas.Add(new SpatialFact { Id = a.Id.Value, Placed = a.Location != null, Area = a.Location != null ? a.Area : 0, Scheme = scheme });
            }
        }

        private static void ReadTypeGuids(Document doc, ModelFacts m)
        {
            foreach (Element t in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                string g = Str(t, BuiltInParameter.IFC_TYPE_GUID);
                if (g.Length > 0) m.TypeGuids.Add((t.Id.Value, g));
            }
        }

        private static double Metres(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);

        /// <summary>The coordinate part of checks.levels_coords_check.</summary>
        private static void ReadCoordinates(Document doc, ModelFacts m)
        {
            try
            {
                XYZ pos = BasePoint.GetProjectBasePoint(doc).SharedPosition;
                (m.BasePointE, m.BasePointN, m.BasePointZ) = (Metres(pos.X), Metres(pos.Y), Metres(pos.Z));
            }
            catch (Exception)
            {
                ProjectPosition loc = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);
                (m.BasePointE, m.BasePointN, m.BasePointZ) = (Metres(loc.EastWest), Metres(loc.NorthSouth), Metres(loc.Elevation));
            }
            try { m.AngleToTrueNorth = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero).Angle * 180 / Math.PI; } catch (Exception) { }
            try
            {
                SiteLocation site = doc.SiteLocation;
                m.Latitude = site.Latitude * 180 / Math.PI;
                m.Longitude = site.Longitude * 180 / Math.PI;
                m.PlaceName = site.PlaceName ?? "";
            }
            catch (Exception) { }
            m.LinkInstances = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).GetElementCount();
        }

        /// <summary>ifcexport.saved_setups: every IFC exporter schema we can read, old key/value or JSON form.</summary>
        internal static void ReadExportSetupsFor(Document doc, ModelFacts m) => ReadExportSetups(doc, m);

        private static void ReadExportSetups(Document doc, ModelFacts m)
        {
            var unreadable = new SortedSet<string>(StringComparer.Ordinal);
            foreach (DataStorage ds in new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>())
            {
                foreach (Guid g in ds.GetEntitySchemaGuids())
                {
                    Schema? s = Schema.Lookup(g);
                    if (s == null || (s.SchemaName ?? "").IndexOf("ifc", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Entity ent;
                    try { ent = ds.GetEntity(s); }
                    catch (Exception) { unreadable.Add(s.SchemaName ?? ""); continue; }
                    foreach (Field f in s.ListFields())
                    {
                        try
                        {
                            if (f.ContainerType == ContainerType.Map)
                            {
                                IDictionary<string, string> map = ent.Get<IDictionary<string, string>>(f);
                                if (map.ContainsKey("Name"))
                                    m.ExportSetups[map["Name"]] = map.ToDictionary(kv => kv.Key, kv => (object?)kv.Value, StringComparer.Ordinal);
                                else
                                    foreach (var kv in map)
                                        if (AsDict(kv.Value) is IDictionary<string, object?> inner)
                                            m.ExportSetups[inner.Str("Name") ?? kv.Key] = inner;
                            }
                            else if (f.ContainerType == ContainerType.Simple && f.ValueType == typeof(string))
                            {
                                if (AsDict(ent.Get<string>(f)) is IDictionary<string, object?> d && d.Str("Name") is string name)
                                    m.ExportSetups[name] = d;
                            }
                        }
                        catch (Exception) { /* as pyRevit: skip a field we cannot read */ }
                    }
                }
            }
            m.UnreadableExportSchemas.AddRange(unreadable);
        }

        private static IDictionary<string, object?>? AsDict(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { return MiniJson.Parse(text!).Obj(); } catch (FormatException) { return null; }
        }

        // ── Small helpers ───────────────────────────────────────────────────────

        /// <summary>revitutil.str_param</summary>
        internal static string Str(Element e, BuiltInParameter bip)
        {
            try
            {
                Parameter? p = e.get_Parameter(bip);
                if (p == null || !p.HasValue) return "";
                return (p.AsString() ?? "").Trim();
            }
            catch (Exception) { return ""; }
        }

        /// <summary>The value string ifcclass._export_flag compares, or null when there is no value.</summary>
        private static string? Flag(Element e, BuiltInParameter bip)
        {
            try
            {
                Parameter? p = e.get_Parameter(bip);
                return p != null && p.HasValue ? p.AsValueString() ?? "" : null;
            }
            catch (Exception) { return null; }
        }

        private static string? ObjectTypeValue(Element e, string name)
        {
            Parameter? p = e.LookupParameter(name);
            if (p == null || !p.HasValue || p.StorageType != StorageType.String) return null;
            string v = (p.AsString() ?? "").Trim();
            return v.Length > 0 ? v : null;
        }

        private static readonly HashSet<string> SkipCategories = new HashSet<string>(StringComparer.Ordinal)
        {
            "OST_RvtLinks", "OST_IOSModelGroups", "OST_Assemblies", "OST_Lines", "OST_SketchLines",
            "OST_Cameras", "OST_Mass", "OST_MassForm", "OST_PipingSystem", "OST_DuctSystem",
            "OST_ElectricalCircuit", "OST_DuctInsulations", "OST_PipeInsulations", "OST_DuctLinings",
            "OST_ProjectBasePoint", "OST_SharedBasePoint", "OST_InternalOriginPoint", "OST_Levels",
            "OST_Grids", "OST_CLines", "OST_MEPSpaceSeparationLines", "OST_RoomSeparationLines",
            "OST_AreaSchemeLines", "OST_SectionBox", "OST_Materials", "OST_PointClouds",
            "OST_RasterImages", "OST_SiteProperty", "OST_SitePropertyLineSegment", "OST_ImportObjectStyles",
            "OST_Sheets", "OST_Views", "OST_PropertySet", "OST_PreviewLegendComponents", "OST_Viewers",
            "OST_CurtainGrids", "OST_CurtainGridsWall", "OST_CurtainGridsRoof", "OST_CurtainGridsSystem",
            "OST_CurtainGridsCurtaSystem", "OST_RailingRailPathExtensionLines", "OST_RailingRailPathLines",
            "OST_StairsRailingBaluster", "OST_RailingSupport", "OST_RailingTermination", "OST_RailingSystemHardware",
            "OST_StairsSketchPathLines", "OST_StairsSketchRunLines", "OST_StairsSketchLandingCenterLines",
            "OST_SWallRectOpening", "OST_ArcWallRectOpening", "OST_FloorOpening", "OST_ShaftOpening",
            "OST_RoofOpening", "OST_ColumnOpening", "OST_StructuralFramingOpening", "OST_IOS_GeoSite",
            "OST_ReferencePoints", "OST_AnalyticalNodes", "OST_MEPAnalyticalNetwork", "OST_Matchline",
            "OST_DividedSurface", "OST_DividedPath", "OST_AdaptivePoints", "OST_DSR_LeaderTickMarkStyleId",
            "OST_AnalysisDisplayStyle", "OST_PipeSegments", "OST_SunStudy", "OST_SunPath",
            "OST_StairsSketchBoundaryLines", "OST_StairsSketchRiserLines", "OST_TopographyContours",
        };
    }

    /// <summary>
    /// The 3D view the model is exported from, and why an element would not show in it
    /// (checks.export_check / _diagnose). Picked as pyRevit's view list orders them: the first
    /// non-template 3D view with "ifc" in its name, else the first by name.
    /// </summary>
    internal sealed class ExportView
    {
        private readonly ElementId? _phase;
        private readonly WorksetDefaultVisibilitySettings? _wsDefaults;

        private ExportView(Document doc, View3D view)
        {
            View = view;
            Visible = new HashSet<long>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds().Select(i => i.Value));
            try { _phase = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId(); } catch (Exception) { _phase = null; }
            if (doc.IsWorkshared)
                try { _wsDefaults = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc); } catch (Exception) { }
        }

        public View3D View { get; }
        public HashSet<long> Visible { get; }

        /// <summary>The 3D view named "IFC" (not a template), the view the RSP export setup exports from.</summary>
        public static ExportView? Pick(Document doc)
        {
            View3D? v = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(x => !x.IsTemplate && IsRequiredName(x.Name));
            return v == null ? null : new ExportView(doc, v);
        }

        /// <summary>When there is no "IFC" 3D view: views that look meant for export, to suggest renaming.</summary>
        public static List<string> Candidates(Document doc)
        {
            var names = new List<string>();
            foreach (View x in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            {
                if (x.IsTemplate) continue;
                if (x is View3D && x.Name.IndexOf("ifc", StringComparison.OrdinalIgnoreCase) >= 0) names.Add(x.Name);
                else if (!(x is View3D) && IsRequiredName(x.Name)) names.Add(x.Name + " (not a 3D view)");
            }
            names.Sort(StringComparer.Ordinal);
            return names;
        }

        private static bool IsRequiredName(string name) =>
            string.Equals(name.Trim(), CxPreflight.Core.Checks.ModelFacts.RequiredExportView, StringComparison.OrdinalIgnoreCase);

        public string Diagnose(Document doc, Element e)
        {
            try { if (e.Category != null && View.GetCategoryHidden(e.Category.Id)) return "Category hidden in the export view"; } catch (Exception) { }
            try { if (e.IsHidden(View)) return "Element hidden in the export view"; } catch (Exception) { }
            if (doc.IsWorkshared)
            {
                try
                {
                    WorksetVisibility vis = View.GetWorksetVisibility(e.WorksetId);
                    if (vis == WorksetVisibility.Hidden) return "Workset hidden in the export view";
                    if (vis == WorksetVisibility.UseGlobalSetting && _wsDefaults != null && !_wsDefaults.IsWorksetVisible(e.WorksetId))
                        return "Workset hidden by default";
                }
                catch (Exception) { }
            }
            try
            {
                DesignOption? opt = e.DesignOption;
                if (opt != null && !opt.IsPrimary) return "In a non-primary design option";
            }
            catch (Exception) { }
            if (_phase != null)
            {
                try
                {
                    ElementOnPhaseStatus st = e.GetPhaseStatus(_phase);
                    if (st == ElementOnPhaseStatus.Future) return "Created in a later phase than the export view";
                    if (st == ElementOnPhaseStatus.Demolished || st == ElementOnPhaseStatus.Past) return "Demolished in the export view phase";
                }
                catch (Exception) { }
            }
            return CatchAll;
        }

        /// <summary>pyRevit's reason when none of the specific ones applies (kept for parity).</summary>
        public const string CatchAll = "Cut by section box or crop, or removed by a view filter";

        private List<FilterElement>? _hidingFilters;

        /// <summary>Which part of <see cref="CatchAll"/> it is: a view filter, the section box, the crop, or none (not drawn in 3D).</summary>
        public string Pinpoint(Document doc, Element e)
        {
            try
            {
                if (_hidingFilters == null)
                {
                    _hidingFilters = new List<FilterElement>();
                    foreach (ElementId fid in View.GetFilters())
                        if (!View.GetFilterVisibility(fid) && doc.GetElement(fid) is FilterElement f) _hidingFilters.Add(f);
                }
                foreach (FilterElement f in _hidingFilters)
                {
                    if (f is SelectionFilterElement sel && sel.GetElementIds().Contains(e.Id)) return "Removed by a view filter";
                    if (f is ParameterFilterElement pf && e.Category != null && pf.GetCategories().Contains(e.Category.Id))
                    {
                        ElementFilter? ef = pf.GetElementFilter();
                        if (ef == null || ef.PassesFilter(e)) return "Removed by a view filter";
                    }
                }
            }
            catch (Exception) { }
            try
            {
                if (View.IsSectionBoxActive && !InsideBox(View.GetSectionBox(), e.get_BoundingBox(null))) return "Outside the section box";
            }
            catch (Exception) { }
            try { if (View.CropBoxActive) return "Outside the view's crop"; } catch (Exception) { }
            return "Not drawn in 3D views";
        }

        private static bool InsideBox(BoundingBoxXYZ box, BoundingBoxXYZ? bb)
        {
            if (bb == null) return false;
            Transform inv = box.Transform.Inverse;
            double[] lo = { double.MaxValue, double.MaxValue, double.MaxValue }, hi = { double.MinValue, double.MinValue, double.MinValue };
            foreach (double x in new[] { bb.Min.X, bb.Max.X })
                foreach (double y in new[] { bb.Min.Y, bb.Max.Y })
                    foreach (double z in new[] { bb.Min.Z, bb.Max.Z })
                    {
                        XYZ p = inv.OfPoint(new XYZ(x, y, z));
                        lo[0] = Math.Min(lo[0], p.X); lo[1] = Math.Min(lo[1], p.Y); lo[2] = Math.Min(lo[2], p.Z);
                        hi[0] = Math.Max(hi[0], p.X); hi[1] = Math.Max(hi[1], p.Y); hi[2] = Math.Max(hi[2], p.Z);
                    }
            return hi[0] >= box.Min.X && lo[0] <= box.Max.X && hi[1] >= box.Min.Y && lo[1] <= box.Max.Y && hi[2] >= box.Min.Z && lo[2] <= box.Max.Z;
        }
    }
}
