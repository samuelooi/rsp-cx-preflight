using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// project.json of a .cxproject folder (HANDOVER §5): CX Radar's "rsp-ifcsg-project" version 2,
    /// with Preflight's part under "preflight": the COP edition (K-04), typologies per block (K-03),
    /// roles (K-01, decision 9), the files and their roles (K-08, K-40, K-41), the optional
    /// parameters (K-46, K-47) and the blank rules (K-49). Fields this class doesn't know are kept
    /// as they were, so a save never drops what Radar wrote.
    /// </summary>
    public sealed class CxProject
    {
        public const string Format = "rsp-ifcsg-project";
        public const int Version = 2;

        private readonly IDictionary<string, object?> _root;

        private CxProject(IDictionary<string, object?> root) => _root = root;

        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string Developer { get; set; } = "";
        /// <summary>"design" or "construction" (Radar's two gateways).</summary>
        public string Gateway { get; set; } = "design";
        /// <summary>One COP edition for the whole project (K-04): "3.1" or "4"; "" until chosen.</summary>
        public string Edition { get; set; } = "";
        public List<BlockTypology> Typologies { get; } = new List<BlockTypology>();
        public List<string> BimLeads { get; } = new List<string>();
        public List<string> ProjectArchitects { get; } = new List<string>();
        public List<ProjectFile> Files { get; } = new List<ProjectFile>();
        public List<OptionalParam> Optional { get; } = new List<OptionalParam>();
        public List<BlankRule> BlankRules { get; } = new List<BlankRule>();
        /// <summary>K-01: the BIM Lead who checked the form the Project Architect filled; cleared when the form changes.</summary>
        public string CheckedBy { get; set; } = "";
        public string CheckedAt { get; set; } = "";
        public List<HistoryEntry> History { get; } = new List<HistoryEntry>();
        public string Saved { get; private set; } = "";

        public string Label => string.Join(" · ", new[] { Code, Name }.Where(s => s.Length > 0)) is string l && l.Length > 0 ? l : "Untitled project";

        // ── Roles (K-01, decision 9) ─────────────────────────────────────────

        public bool IsBimLead(string user) => BimLeads.Any(u => SameUser(u, user));
        public bool IsProjectArchitect(string user) => ProjectArchitects.Any(u => SameUser(u, user));
        /// <summary>The setup form: the Project Architect fills it, the BIM Lead owns it. Anyone may start a project with no BIM Lead yet.</summary>
        public bool CanEditForm(string user) => BimLeads.Count == 0 || IsBimLead(user) || IsProjectArchitect(user);
        /// <summary>Files, roles, people, optional parameters and blank rules: the BIM Lead only (K-01, K-47, K-49).</summary>
        public bool CanEditSetup(string user) => BimLeads.Count == 0 || IsBimLead(user);

        public static bool SameUser(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

        // ── Files ────────────────────────────────────────────────────────────

        public IEnumerable<ProjectFile> ActiveFiles => Files.Where(f => f.Active);

        public ProjectFile? FindFile(string revitTitle)
        {
            string key = Rules.FileSettingsStore.ModelKey(revitTitle);
            return Files.FirstOrDefault(f => f.Active && string.Equals(Rules.FileSettingsStore.ModelKey(f.Name), key, StringComparison.OrdinalIgnoreCase));
        }

        public string NextFileId() => "f" + (Files.Select(f => int.TryParse(f.Id.TrimStart('f'), out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1);
        public string NextRuleId() => "r" + (BlankRules.Select(r => int.TryParse(r.Id.TrimStart('r'), out int n) ? n : 0).DefaultIfEmpty(0).Max() + 1);

        // ── Reading and writing ──────────────────────────────────────────────

        public static CxProject New(string code, string name)
        {
            var p = new CxProject(new Dictionary<string, object?>(StringComparer.Ordinal)) { Code = code.Trim(), Name = name.Trim() };
            return p;
        }

        public static CxProject Parse(string json)
        {
            IDictionary<string, object?> root = MiniJson.Parse(json).Obj() ?? throw new FormatException("project.json is not a JSON object.");
            if (root.Str("format") != Format) throw new FormatException("Not a CX project file (format " + (root.Str("format") ?? "missing") + ").");
            if (root.Get("version") is double v && v > Version) throw new FormatException($"Saved by a newer version (format {v}).");
            var p = new CxProject(root);
            var proj = root.Get("project").Obj();
            p.Code = proj.Str("code") ?? "";
            p.Name = proj.Str("name") ?? "";
            p.Developer = proj.Str("developer") ?? "";
            p.Gateway = root.Get("submission").Obj().Str("gateway") == "construction" ? "construction" : "design";
            p.Saved = root.Str("saved") ?? "";
            var pf = root.Get("preflight").Obj();
            p.Edition = pf.Str("edition") ?? "";
            p.CheckedBy = pf.Str("checkedBy") ?? "";
            p.CheckedAt = pf.Str("checkedAt") ?? "";
            foreach (var t in pf.Objs("typologies")) p.Typologies.Add(new BlockTypology { Block = t.Str("block") ?? "", Typology = t.Str("typology") ?? "" });
            var roles = pf.Get("roles").Obj();
            p.BimLeads.AddRange(roles.Strs("bimLeads"));
            p.ProjectArchitects.AddRange(roles.Strs("projectArchitects"));
            foreach (var f in pf.Objs("files")) p.Files.Add(ProjectFile.From(f));
            foreach (var o in pf.Objs("optional")) p.Optional.Add(new OptionalParam { Parameter = o.Str("parameter") ?? "", Reason = o.Str("reason") ?? "", By = o.Str("by") ?? "", At = o.Str("at") ?? "" });
            foreach (var r in pf.Objs("blankRules")) p.BlankRules.Add(BlankRule.From(r));
            foreach (var h in pf.Objs("history")) p.History.Add(new HistoryEntry { At = h.Str("at") ?? "", By = h.Str("by") ?? "", What = h.Str("what") ?? "" });
            return p;
        }

        public string ToJson(DateTime now)
        {
            Saved = now.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture);
            _root["format"] = Format;
            _root["version"] = (double)Version;
            var proj = _root.Get("project").Obj() ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            proj["code"] = Code;
            proj["name"] = Name;
            proj["developer"] = Developer;
            if (!(proj.Get("lots") is List<object?>)) proj["lots"] = new List<object?>();
            // Radar's expected files: the IFC each exported file gives (K-33: named after the Revit file).
            proj["files"] = ActiveFiles.Where(f => f.Role == FileRoles.Exported)
                .Select(f => (object?)(f.Kind == "ifc" ? f.Name : Rules.FileSettingsStore.ModelKey(f.Name) + ".ifc")).ToList();
            _root["project"] = proj;
            var sub = _root.Get("submission").Obj() ?? new Dictionary<string, object?>(StringComparer.Ordinal);
            sub["gateway"] = Gateway;
            if (!(sub.Get("authorities") is List<object?>)) sub["authorities"] = new List<object?>();   // K-06: always all
            _root["submission"] = sub;
            if (!_root.ContainsKey("models")) _root["models"] = new List<object?>();
            _root["preflight"] = new Dictionary<string, object?>
            {
                ["edition"] = Edition,
                ["checkedBy"] = CheckedBy,
                ["checkedAt"] = CheckedAt,
                ["typologies"] = Typologies.Select(t => (object?)new Dictionary<string, object?> { ["block"] = t.Block, ["typology"] = t.Typology }).ToList(),
                ["roles"] = new Dictionary<string, object?>
                {
                    ["bimLeads"] = BimLeads.Cast<object?>().ToList(),
                    ["projectArchitects"] = ProjectArchitects.Cast<object?>().ToList(),
                },
                ["files"] = Files.Select(f => (object?)f.ToJson()).ToList(),
                ["optional"] = Optional.Select(o => (object?)new Dictionary<string, object?> { ["parameter"] = o.Parameter, ["reason"] = o.Reason, ["by"] = o.By, ["at"] = o.At }).ToList(),
                ["blankRules"] = BlankRules.Select(r => (object?)r.ToJson()).ToList(),
                ["history"] = History.Select(h => (object?)new Dictionary<string, object?> { ["at"] = h.At, ["by"] = h.By, ["what"] = h.What }).ToList(),
            };
            _root["saved"] = Saved;
            return MiniJson.Write(_root, indent: true) + "\n";
        }

        /// <summary>The optional list as one comparable string (what each model's copy is checked against, K-47).</summary>
        public string OptionalKey => OptionalKeyOf(Optional.Select(o => o.Parameter));

        public static string OptionalKeyOf(IEnumerable<string> names) =>
            string.Join("|", names.Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal));
    }

    public static class FileRoles
    {
        /// <summary>K-40: exported to IFC.</summary>
        public const string Exported = "exported";
        /// <summary>K-40: reference only, not exported.</summary>
        public const string Reference = "reference";
        /// <summary>K-40: the grids and levels master; the storey check compares the blocks against it.</summary>
        public const string Datum = "datum";

        public static readonly IReadOnlyList<string> All = new[] { Exported, Reference, Datum };

        public static string Label(string role) => role switch
        {
            Exported => "Exported to IFC",
            Datum => "Datum",
            _ => "Reference only",
        };
    }

    public sealed class BlockTypology
    {
        public string Block { get; set; } = "";
        public string Typology { get; set; } = "";
    }

    public sealed class HistoryEntry
    {
        public string At { get; set; } = "";
        public string By { get; set; } = "";
        public string What { get; set; } = "";
    }

    /// <summary>One file of the project: a Revit model or a consultant IFC (decision 7, K-40).</summary>
    public sealed class ProjectFile
    {
        public string Id { get; set; } = "";
        /// <summary>The Revit file's name without ".rvt", or the IFC's file name.</summary>
        public string Name { get; set; } = "";
        /// <summary>"revit" or "ifc".</summary>
        public string Kind { get; set; } = "revit";
        public string Path { get; set; } = "";
        /// <summary>From the file name code (K-07): AR, ST, ME…</summary>
        public string Discipline { get; set; } = "";
        public string Block { get; set; } = "";
        public string Role { get; set; } = FileRoles.Reference;
        /// <summary>Why the role was pre-set (K-40): "IFC view", "RSP export setup", "IfcGUIDs stored", "name says DATUM".</summary>
        public List<string> Evidence { get; } = new List<string>();
        /// <summary>K-41: the discipline lead who confirmed the role; "" until confirmed.</summary>
        public string ConfirmedBy { get; set; } = "";
        public string Owner { get; set; } = "";
        /// <summary>Weight in the project %: null = by its exported elements (decision 7); set = the BIM Lead's override.</summary>
        public double? Weight { get; set; }
        public bool Active { get; set; } = true;

        internal static ProjectFile From(IDictionary<string, object?> o)
        {
            var f = new ProjectFile
            {
                Id = o.Str("id") ?? "",
                Name = o.Str("name") ?? "",
                Kind = o.Str("kind") == "ifc" ? "ifc" : "revit",
                Path = o.Str("path") ?? "",
                Discipline = o.Str("discipline") ?? "",
                Block = o.Str("block") ?? "",
                Role = FileRoles.All.Contains(o.Str("role") ?? "") ? o.Str("role")! : FileRoles.Reference,
                ConfirmedBy = o.Str("confirmedBy") ?? "",
                Owner = o.Str("owner") ?? "",
                Weight = o.Get("weight") is double w ? w : (double?)null,
                Active = !(o.Get("active") is bool a) || a,
            };
            f.Evidence.AddRange(o.Strs("evidence"));
            return f;
        }

        internal IDictionary<string, object?> ToJson() => new Dictionary<string, object?>
        {
            ["id"] = Id,
            ["name"] = Name,
            ["kind"] = Kind,
            ["path"] = Path,
            ["discipline"] = Discipline,
            ["block"] = Block,
            ["role"] = Role,
            ["evidence"] = Evidence.Cast<object?>().ToList(),
            ["confirmedBy"] = ConfirmedBy,
            ["owner"] = Owner,
            ["weight"] = Weight,
            ["active"] = Active,
        };
    }

    /// <summary>K-46, K-47: a whole parameter made optional by the BIM Lead with the Project Architect, with a reason.</summary>
    public sealed class OptionalParam
    {
        public string Parameter { get; set; } = "";
        public string Reason { get; set; } = "";
        public string By { get; set; } = "";
        public string At { get; set; } = "";
    }
}
