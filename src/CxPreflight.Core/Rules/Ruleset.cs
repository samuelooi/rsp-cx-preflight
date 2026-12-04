using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Rules
{
    /// <summary>The IFC-SG mapping plus the ARC checklist, with where they came from.</summary>
    public sealed class Ruleset
    {
        public Ruleset(CxMapping mapping, Checklist? checklist, string mappingSha256, string? checklistSha256)
        {
            Mapping = mapping;
            Checklist = checklist;
            MappingSha256 = mappingSha256;
            ChecklistSha256 = checklistSha256;
            // As pyRevit's context(): subtypes the checklist knows count as valid CX subtypes.
            if (checklist != null) mapping.AddSubtypes(checklist.Subtypes);
        }

        public CxMapping Mapping { get; }
        public Checklist? Checklist { get; }
        public string MappingSha256 { get; }
        public string? ChecklistSha256 { get; }
        /// <summary>"3.1" or "4" for an edition folder; null for the pyRevit-compatible files.</summary>
        public string? Edition { get; private set; }
        /// <summary>The edition's Shared Parameters Tool list (GUIDs, groups, categories).</summary>
        public ParameterCatalogue? Catalogue { get; private set; }

        /// <summary>The RSP IFC export standard (rsp_ifc_export_standard.json), or null when there is none.</summary>
        public IDictionary<string, object?>? ExportStandard { get; private set; }
        public string? ExportStandardPath { get; private set; }

        public static Ruleset Load(string mappingPath, string? checklistPath, string? exportStandardPath = null)
        {
            string m = File.ReadAllText(mappingPath, Encoding.UTF8);
            string? c = checklistPath != null && File.Exists(checklistPath) ? File.ReadAllText(checklistPath, Encoding.UTF8) : null;
            var r = new Ruleset(
                CxMapping.Parse(m, mappingPath),
                c != null ? Checklist.Parse(c, checklistPath!) : null,
                Sha256(mappingPath),
                c != null ? Sha256(checklistPath!) : null);
            if (exportStandardPath != null && File.Exists(exportStandardPath))
            {
                r.ExportStandard = MiniJson.Parse(File.ReadAllText(exportStandardPath, Encoding.UTF8)).Obj();
                r.ExportStandardPath = exportStandardPath;
            }
            return r;
        }

        /// <summary>
        /// One edition from the rules folder: cop-&lt;edition&gt;/cx_ifc_config.json and spt_config.xml,
        /// plus the ARC checklist when the edition has one (COP 4), and the shared export standard.
        /// </summary>
        public static Ruleset LoadEdition(string rulesDir, string edition)
        {
            string dir = Path.Combine(rulesDir, "cop-" + edition);
            string mapping = Path.Combine(dir, RulesetLocator.MappingFile);
            if (!File.Exists(mapping)) throw new FileNotFoundException($"No rules for COP {edition} in {dir}.", mapping);
            string checklist = Path.Combine(dir, RulesetLocator.ChecklistFile);
            Ruleset r = Load(mapping, File.Exists(checklist) ? checklist : null, Path.Combine(rulesDir, RulesetLocator.ExportStandardFile));
            r.Edition = edition;
            string spt = Path.Combine(dir, RulesetLocator.CatalogueFile);
            if (File.Exists(spt)) r.Catalogue = ParameterCatalogue.Parse(edition, File.ReadAllText(spt, Encoding.UTF8));
            return r;
        }

        public static string Sha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return string.Concat(sha.ComputeHash(fs).Select(b => b.ToString("x2")));
        }
    }

    /// <summary>
    /// Finds the rules files the way pyRevit cxfd does, so both tools check against the same
    /// rules while they run side by side:
    ///   mapping: newest of the path saved as "cx_config_path" in %APPDATA%\RSP_Tools\config.json,
    ///            the RSP_test copy, and the FlightDeck extension's copy;
    ///   checklist: "cx_checklist_path" if it exists, else the FlightDeck extension's copy.
    /// Falls back to the copies shipped with the add-in (the Rules folder next to it).
    /// </summary>
    public static class RulesetLocator
    {
        public const string MappingFile = "cx_ifc_config.json";
        public const string ChecklistFile = "cx_arc_requirements_rules.json";
        public const string ExportStandardFile = "rsp_ifc_export_standard.json";
        public const string CatalogueFile = "spt_config.xml";

        private static readonly Dictionary<string, (string Key, Ruleset Rules)> EditionCache = new Dictionary<string, (string, Ruleset)>(StringComparer.Ordinal);

        /// <summary>Every edition in the rules folder, each cached until its files change.</summary>
        public static IReadOnlyDictionary<string, Ruleset> LoadEditions(string rulesDir)
        {
            var output = new Dictionary<string, Ruleset>(StringComparer.Ordinal);
            foreach (string e in CopEditions.All)
            {
                string dir = Path.Combine(rulesDir, "cop-" + e);
                if (!Directory.Exists(dir)) continue;
                string key = string.Join("|", Directory.GetFiles(dir).Concat(new[] { Path.Combine(rulesDir, ExportStandardFile) })
                    .Where(File.Exists).OrderBy(p => p, StringComparer.Ordinal).Select(p => p + "@" + File.GetLastWriteTimeUtc(p).Ticks));
                lock (Gate)
                {
                    if (!EditionCache.TryGetValue(e, out var hit) || hit.Key != key)
                        EditionCache[e] = hit = (key, Ruleset.LoadEdition(rulesDir, e));
                    output[e] = hit.Rules;
                }
            }
            return output;
        }

        private static readonly object Gate = new object();
        private static (string Key, Ruleset Rules)? _cache;

        public static (string Mapping, string? Checklist, string? ExportStandard) Locate(string bundledDir, string? appData = null)
        {
            appData ??= Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var rspTools = ReadRspTools(appData);
            string ext = Path.Combine(appData, "pyRevit", "Extensions");
            string flightDeckData = Path.Combine(ext, "RSP_CXFlightDeck.extension", "lib", "cxfd", "data");

            var mappingCandidates = new[]
            {
                rspTools.Str("cx_config_path"),
                Path.Combine(ext, "RSP_test.extension", "RSP_test.tab", "Corenet X.panel", "00 Settings.pushbutton", MappingFile),
                Path.Combine(flightDeckData, MappingFile),
            }.Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).Select(p => p!).ToList();

            string mapping = mappingCandidates.Count > 0
                ? mappingCandidates.OrderByDescending(File.GetLastWriteTimeUtc).First()
                : Path.Combine(bundledDir, MappingFile);

            string? checklist = new[]
            {
                rspTools.Str("cx_checklist_path"),
                Path.Combine(flightDeckData, ChecklistFile),
                Path.Combine(bundledDir, ChecklistFile),
            }.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));

            // ifcexport.standard_path: "cx_export_standard_path", else the FlightDeck copy.
            string? standard = new[]
            {
                rspTools.Str("cx_export_standard_path"),
                Path.Combine(flightDeckData, ExportStandardFile),
                Path.Combine(bundledDir, ExportStandardFile),
            }.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));

            return (mapping, checklist, standard);
        }

        /// <summary>The located ruleset, cached until any of its files changes.</summary>
        public static Ruleset LoadCached(string bundledDir, string? appData = null)
        {
            var (m, c, s) = Locate(bundledDir, appData);
            string key = string.Join("|", new[] { m, c, s }.Select(p => p == null ? "-" : p + "@" + File.GetLastWriteTimeUtc(p).Ticks));
            lock (Gate)
            {
                if (_cache is { } hit && hit.Key == key) return hit.Rules;
                Ruleset r = Ruleset.Load(m, c, s);
                _cache = (key, r);
                return r;
            }
        }

        private static IDictionary<string, object?>? ReadRspTools(string appData)
        {
            string p = Path.Combine(appData, "RSP_Tools", "config.json");
            try { return File.Exists(p) ? MiniJson.Parse(File.ReadAllText(p, Encoding.UTF8)).Obj() : null; }
            catch (Exception) { return null; } // pyRevit ignores a broken file too
        }
    }
}
