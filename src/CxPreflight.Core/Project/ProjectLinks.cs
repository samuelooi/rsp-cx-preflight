using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// Which .cxproject folder a model belongs to, per PC: %APPDATA%\CxPreflight\projects.json
    /// (model name → folder). Needed for cloud models (ACC), which have no folder to search from.
    /// </summary>
    public static class ProjectLinks
    {
        private static readonly object Gate = new object();

        public static string DefaultPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CxPreflight", "projects.json");

        public static string? Get(string title, string? path = null)
        {
            try
            {
                path ??= DefaultPath;
                if (!File.Exists(path)) return null;
                return MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)).Obj().Str(FileSettingsStore.ModelKey(title));
            }
            catch (Exception) { return null; }
        }

        public static void Set(string title, string? root, string? path = null)
        {
            path ??= DefaultPath;
            lock (Gate)
            {
                IDictionary<string, object?> all;
                try { all = File.Exists(path) ? MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)).Obj() ?? new Dictionary<string, object?>() : new Dictionary<string, object?>(); }
                catch (Exception) { all = new Dictionary<string, object?>(); }
                string key = FileSettingsStore.ModelKey(title);
                if (string.IsNullOrEmpty(root)) all.Remove(key); else all[key] = root;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, MiniJson.Write(all, indent: true), new UTF8Encoding(false));
            }
        }

        /// <summary>The project folder for a model: the one linked on this PC, else the nearest one above the model.</summary>
        public static string? Resolve(string title, string modelPath)
        {
            string? linked = Get(title);
            if (ProjectStore.IsProjectFolder(linked)) return linked;
            return ProjectStore.Discover(modelPath);
        }
    }
}
