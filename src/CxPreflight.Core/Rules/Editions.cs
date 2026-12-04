using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    /// <summary>The CORENET X Code of Practice editions Preflight knows.</summary>
    public static class CopEditions
    {
        public const string Cop31 = "3.1";
        public const string Cop4 = "4";
        public static readonly IReadOnlyList<string> All = new[] { Cop31, Cop4 };
        /// <summary>Used when a file has no setting and its bound parameters don't tell.</summary>
        public const string Default = Cop4;

        public static string Label(string edition) => "COP " + edition;
        public static string Other(string edition) => edition == Cop4 ? Cop31 : Cop4;
    }

    /// <summary>The disciplines of the IFC-SG mapping, as its rows spell them.</summary>
    public static class Disciplines
    {
        public const string Arc = "ARC";
        public const string Str = "STR";
        public const string Mep = "MEP";
        public const string ExternalWorks = "External Works";
        public static readonly IReadOnlyList<string> All = new[] { Arc, Str, Mep, ExternalWorks };

        /// <summary>
        /// The discipline from the file name's role code, RSP style "ABCD-RSP-AR-BIM-BLK3-…":
        /// AR -> ARC, ST/SE -> STR, M/E/P codes -> MEP, LA/LS/EW -> External Works. Null when unknown.
        /// </summary>
        public static string? FromFileName(string title)
        {
            string[] f = (title ?? "").Split('-');
            if (f.Length < 3) return null;
            switch (f[2].Trim().ToUpperInvariant())
            {
                case "AR": case "ARC": return Arc;
                case "ST": case "SE": case "STR": return Str;
                case "ME": case "MP": case "MEP": case "EL": case "PL": case "MS": case "FP": case "ACMV": case "SP": return Mep;
                case "LA": case "LS": case "EW": case "EX": return ExternalWorks;
                default: return null;
            }
        }
    }

    /// <summary>One parameter of an edition's Shared Parameters Tool configuration.</summary>
    public sealed class CatalogueParam
    {
        public string Name { get; set; } = "";
        public Guid Guid { get; set; }
        /// <summary>The SPT group: ARC, STR, MEP, External Works, Common, or RSP / housekeeping groups.</summary>
        public string Group { get; set; } = "";
        public string Type { get; set; } = "";
        /// <summary>The Revit spec (data type) id, e.g. "autodesk.spec:spec.string-2.0.0".</summary>
        public string Spec { get; set; } = "";
        /// <summary>The Properties palette group id, e.g. "autodesk.parameter.group:ifc-1.0.0".</summary>
        public string GroupUnder { get; set; } = "";
        public bool IsInstance { get; set; }
        public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// An edition's parameter list: the IFC+SG Shared Parameters Tool configuration (spt_config.xml),
    /// with each parameter's GUID, discipline group and Revit categories. The GUIDs tell which
    /// edition's shared parameter file a parameter in a model was loaded from.
    /// </summary>
    public sealed class ParameterCatalogue
    {
        private static readonly HashSet<string> CxGroups = new HashSet<string>(StringComparer.Ordinal)
            { "ARC", "STR", "MEP", "External Works", "Common" };

        public ParameterCatalogue(string edition, string description, IEnumerable<CatalogueParam> ps)
        {
            Edition = edition;
            Description = description;
            ByName = new Dictionary<string, CatalogueParam>(StringComparer.Ordinal);
            foreach (CatalogueParam p in ps) ByName[p.Name] = p;
        }

        public string Edition { get; }
        public string Description { get; }
        public Dictionary<string, CatalogueParam> ByName { get; }

        /// <summary>CX parameters only (not RSP's own or housekeeping groups).</summary>
        public IEnumerable<CatalogueParam> CxParams => ByName.Values.Where(p => CxGroups.Contains(p.Group));

        public bool IsCx(string name) => ByName.TryGetValue(name, out CatalogueParam? p) && CxGroups.Contains(p.Group);

        public static ParameterCatalogue Parse(string edition, string xml)
        {
            XElement root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty SPT configuration.");
            var ps = root.Element("Parameters")?.Elements("Parameter").Select(p => new CatalogueParam
            {
                // The COP 4 SPT file has trailing spaces on some names ("BasePlateMaterial "); Revit binds them trimmed.
                Name = ((string?)p.Attribute("Name") ?? "").Trim(),
                Guid = Guid.TryParse((string?)p.Attribute("GUID"), out Guid g) ? g : Guid.Empty,
                Group = (string?)p.Attribute("Group") ?? "",
                Type = (string?)p.Attribute("Type") ?? "",
                Spec = (string?)p.Attribute("UnitType") ?? "",
                GroupUnder = (string?)p.Attribute("GroupUnder") ?? "",
                IsInstance = string.Equals((string?)p.Attribute("IsInstance"), "True", StringComparison.OrdinalIgnoreCase),
                Categories = p.Element("Categories")?.Elements("Category").Select(c => (string?)c.Attribute("Name") ?? "").ToList()
                             ?? new List<string>(),
            }) ?? Enumerable.Empty<CatalogueParam>();
            return new ParameterCatalogue(edition, (string?)root.Attribute("Description") ?? "", ps);
        }
    }

    /// <summary>Which edition a model's parameters were loaded from, and why we think so.</summary>
    public sealed class EditionEvidence
    {
        public string? Edition { get; set; }
        /// <summary>Bound shared parameters whose GUID only the given edition uses (name in both with a new GUID, or a name only it has).</summary>
        public Dictionary<string, List<string>> OnlyIn { get; } = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        public string Describe() =>
            OnlyIn.Count == 0 || OnlyIn.Values.All(v => v.Count == 0)
                ? "no edition-specific parameters bound"
                : string.Join(", ", CopEditions.All.Select(e => $"{(OnlyIn.TryGetValue(e, out var l) ? l.Count : 0)} {CopEditions.Label(e)}-only"));

        /// <summary>
        /// Counts the bound shared parameters that match only one edition (by name and GUID).
        /// The edition with clearly more matches wins; a tie or nothing says null.
        /// </summary>
        public static EditionEvidence Detect(IEnumerable<ParameterBinding> bindings, IReadOnlyDictionary<string, ParameterCatalogue> catalogues)
        {
            var ev = new EditionEvidence();
            foreach (string e in catalogues.Keys) ev.OnlyIn[e] = new List<string>();
            foreach (ParameterBinding b in bindings.Where(b => b.IsShared))
            {
                var matches = catalogues.Where(kv => kv.Value.ByName.TryGetValue(b.Name, out CatalogueParam? p)
                                                     && (b.Guid == null || p.Guid == b.Guid) && kv.Value.IsCx(b.Name))
                                        .Select(kv => kv.Key).ToList();
                if (matches.Count == 1) ev.OnlyIn[matches[0]].Add(b.Name);
            }
            var ranked = ev.OnlyIn.OrderByDescending(kv => kv.Value.Count).ToList();
            if (ranked.Count > 0 && ranked[0].Value.Count > 0 && (ranked.Count == 1 || ranked[0].Value.Count > ranked[1].Value.Count))
                ev.Edition = ranked[0].Key;
            return ev;
        }
    }

    /// <summary>
    /// Per-file settings set in the sidebar: the COP edition and the disciplines the file carries.
    /// Kept per user in %APPDATA%\CxPreflight\files.json until the project folder's project.json
    /// takes over (P3, set by the BIM Lead).
    /// </summary>
    public sealed class FileSettings
    {
        public string? Edition { get; set; }
        public List<string>? Disciplines { get; set; }
    }

    public static class FileSettingsStore
    {
        private static readonly object Gate = new object();

        public static string DefaultPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CxPreflight", "files.json");

        /// <summary>The model's name without the suffixes Revit adds to local and detached copies.</summary>
        public static string ModelKey(string title, string? userName = null)
        {
            string t = (title ?? "").Trim();
            if (t.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 4);
            // Local copies end in "_<user>", detached ones in "_detached", in either order.
            bool cut = true;
            while (cut)
            {
                cut = false;
                foreach (string suffix in new[] { "_detached", "_" + (userName ?? Environment.UserName) })
                    if (suffix.Length > 1 && t.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { t = t.Substring(0, t.Length - suffix.Length); cut = true; }
            }
            return t;
        }

        public static FileSettings Get(string title, string? path = null)
        {
            var all = ReadAll(path ?? DefaultPath);
            string key = ModelKey(title);
            // Keys saved before the suffix fix may still carry "_detached": match them by their cleaned name.
            var o = all.Get(key).Obj() ?? all.Where(kv => ModelKey(kv.Key) == key).Select(kv => kv.Value.Obj()).LastOrDefault(v => v != null);
            if (o == null) return new FileSettings();
            return new FileSettings
            {
                Edition = o.Str("edition"),
                Disciplines = o.Get("disciplines") is List<object?> l ? l.OfType<string>().ToList() : null,
            };
        }

        public static void Set(string title, FileSettings s, string? path = null)
        {
            path ??= DefaultPath;
            lock (Gate)
            {
                var all = ReadAll(path);
                all[ModelKey(title)] = new Dictionary<string, object?>
                {
                    ["edition"] = s.Edition,
                    ["disciplines"] = s.Disciplines,
                    ["savedAt"] = DateTime.Now.ToString("s"),
                };
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, MiniJson.Write(all, indent: true), new UTF8Encoding(false));
            }
        }

        private static IDictionary<string, object?> ReadAll(string path)
        {
            try { return File.Exists(path) ? MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)).Obj() ?? new Dictionary<string, object?>() : new Dictionary<string, object?>(); }
            catch (Exception) { return new Dictionary<string, object?>(); } // a broken file must never stop a check
        }
    }

    /// <summary>The edition and disciplines a run uses, and where each came from (shown in the sidebar).</summary>
    public sealed class FileScope
    {
        public string Edition { get; set; } = CopEditions.Default;
        public string EditionSource { get; set; } = "";
        /// <summary>False when the edition is only the default: nothing in the model or the settings says which it is.</summary>
        public bool EditionKnown { get; set; } = true;
        public EditionEvidence Evidence { get; set; } = new EditionEvidence();
        /// <summary>Empty means every discipline.</summary>
        public IReadOnlyList<string> Disciplines { get; set; } = Array.Empty<string>();
        public string DisciplineSource { get; set; } = "";

        /// <summary>
        /// Edition: the sidebar setting, else what the bound GUIDs show, else COP 4.
        /// Disciplines: the sidebar setting, else pyRevit Project Setup, else the file name's role code, else all.
        /// </summary>
        public static FileScope Resolve(string title, FileSettings settings, ProjectSetup setup, EditionEvidence evidence)
        {
            var s = new FileScope { Evidence = evidence };
            if (!string.IsNullOrEmpty(settings.Edition)) { s.Edition = settings.Edition!; s.EditionSource = "set by you"; }
            else if (evidence.Edition != null) { s.Edition = evidence.Edition; s.EditionSource = "detected from the parameters"; }
            else { s.Edition = CopEditions.Default; s.EditionSource = "not known: choose it"; s.EditionKnown = false; }

            if (settings.Disciplines != null) { s.Disciplines = settings.Disciplines; s.DisciplineSource = "set in Preflight"; }
            else if (setup.Disciplines != null && setup.Disciplines.Count > 0) { s.Disciplines = setup.Disciplines; s.DisciplineSource = "from pyRevit Project Setup"; }
            else if (Rules.Disciplines.FromFileName(title) is string d) { s.Disciplines = new[] { d }; s.DisciplineSource = "from the file name"; }
            else { s.Disciplines = Array.Empty<string>(); s.DisciplineSource = "not set: all disciplines"; }
            return s;
        }

        public string DisciplinesText => Disciplines.Count == 0 ? "All disciplines" : string.Join(", ", Disciplines);
    }
}
