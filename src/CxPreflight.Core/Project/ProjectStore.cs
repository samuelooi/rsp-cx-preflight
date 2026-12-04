using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// The .cxproject folder (HANDOVER §5), synced by OneDrive from SharePoint / Teams (K-09):
    /// <code>
    /// ABCD.cxproject/
    ///   project.json                  BIM Lead: setup, files, roles, optional list, blank rules
    ///   models/&lt;file id&gt;.json         Preflight: one record per Revit file
    ///   models/&lt;file id&gt;.guids.txt    Preflight: the file's IFC GlobalIds (cross-file duplicates)
    ///   log/&lt;yyyy-mm&gt;/&lt;user&gt;.jsonl     each person's events, append-only
    ///   submissions/                  snapshots (second slice)
    /// </code>
    /// One writer per file, so OneDrive never has to merge two people's edits. Writes go to a
    /// temporary file first and replace the old one, so a reader never sees half a file.
    /// </summary>
    public static class ProjectStore
    {
        public const string Extension = ".cxproject";
        public const string ProjectFile = "project.json";

        /// <summary>Creates &lt;parent&gt;/&lt;code&gt;.cxproject with its sub-folders; returns its path.</summary>
        public static string Create(string parent, string code)
        {
            string safe = new string((code.Trim().Length > 0 ? code.Trim() : "project").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray());
            string root = Path.Combine(parent, safe + Extension);
            foreach (string sub in new[] { "", "models", "log", "submissions" }) Directory.CreateDirectory(Path.Combine(root, sub));
            return root;
        }

        public static bool IsProjectFolder(string? dir) =>
            !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && File.Exists(Path.Combine(dir, ProjectFile));

        /// <summary>
        /// The .cxproject folder for a model on disk: the nearest one beside the model or in a folder
        /// above it. Null for cloud models (ACC) and models outside any project folder.
        /// </summary>
        public static string? Discover(string? modelPath, int levels = 6)
        {
            if (string.IsNullOrEmpty(modelPath) || modelPath!.Contains("://")) return null;
            try
            {
                string? dir = Path.GetDirectoryName(modelPath);
                for (int i = 0; i < levels && !string.IsNullOrEmpty(dir); i++)
                {
                    foreach (string d in Directory.EnumerateDirectories(dir!, "*" + Extension))
                        if (IsProjectFolder(d)) return d;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch (Exception) { }   // an unreadable folder just means "no project found"
            return null;
        }

        public static CxProject Load(string root) =>
            CxProject.Parse(File.ReadAllText(Path.Combine(root, ProjectFile), Encoding.UTF8));

        public static void Save(string root, CxProject p, DateTime now) =>
            WriteAtomic(Path.Combine(root, ProjectFile), p.ToJson(now));

        public static void WriteModel(string root, ModelRecord r, IEnumerable<string>? guids)
        {
            string dir = Path.Combine(root, "models");
            Directory.CreateDirectory(dir);
            WriteAtomic(Path.Combine(dir, r.Id + ".json"), r.ToJson());
            if (guids != null)
            {
                var sorted = guids.Where(g => g.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(g => g, StringComparer.Ordinal).ToList();
                string path = Path.Combine(dir, r.Id + ".guids.txt");
                string text = string.Join("\n", sorted) + "\n";
                // Large and rarely changed: rewrite only when it differs, to spare OneDrive the upload.
                if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != text) WriteAtomic(path, text);
            }
        }

        /// <summary>Every Preflight model record in the folder; unreadable ones are skipped.</summary>
        public static List<ModelRecord> LoadModels(string root)
        {
            var list = new List<ModelRecord>();
            string dir = Path.Combine(root, "models");
            if (!Directory.Exists(dir)) return list;
            foreach (string f in Directory.EnumerateFiles(dir, "*.json"))
            {
                try { list.Add(ModelRecord.Parse(File.ReadAllText(f, Encoding.UTF8))); }
                catch (Exception) { }
            }
            return list;
        }

        public static HashSet<string> LoadGuids(string root, string fileId)
        {
            string path = Path.Combine(root, "models", fileId + ".guids.txt");
            try
            {
                return File.Exists(path)
                    ? new HashSet<string>(File.ReadAllLines(path, Encoding.UTF8).Where(l => l.Length > 0), StringComparer.Ordinal)
                    : new HashSet<string>(StringComparer.Ordinal);
            }
            catch (Exception) { return new HashSet<string>(StringComparer.Ordinal); }
        }

        /// <summary>Appends events to log/&lt;yyyy-mm&gt;/&lt;user&gt;.jsonl (one JSON object per line).</summary>
        public static void AppendLog(string root, string user, DateTime now, IEnumerable<string> lines)
        {
            string dir = Path.Combine(root, "log", now.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);
            string safe = new string(user.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            File.AppendAllText(Path.Combine(dir, safe + ".jsonl"), string.Concat(lines.Select(l => l + "\n")), new UTF8Encoding(false));
        }

        public static string LogFolder(string root) => Path.Combine(root, "log");

        private static void WriteAtomic(string path, string text)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }
}
