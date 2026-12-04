using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using CxPreflight.Core;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// Entry point for the parity dump, called by the pyRevit "Dump Parity" button and by
    /// tools/parity/run_parity.py (pyrevit run), so both files come from one Revit session
    /// without relying on Shift+click. Must be called in a Revit API context.
    /// </summary>
    public static class Parity
    {
        public static string Folder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "CxPreflight", "parity");

        /// <summary>
        /// Runs every check on <paramref name="doc"/> and writes &lt;model&gt;.preflight.json.
        /// On failure writes &lt;model&gt;.preflight.error.txt with the stack trace and rethrows.
        /// </summary>
        public static string Write(Document doc)
        {
            string errorFile = Path.Combine(Folder, SafeName(doc.Title) + ".preflight.error.txt");
            try
            {
                string bundled = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "", "Rules");
                Ruleset rules = RulesetLocator.LoadCached(bundled);
                ModelSummary s = ModelReader.Read(doc, rules, writeParity: true, rethrow: true);
                if (s.ParityFile == null) throw new InvalidOperationException(s.RulesError ?? "No parity file was written.");
                if (File.Exists(errorFile)) File.Delete(errorFile);
                return s.ParityFile;
            }
            catch (Exception ex)
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(errorFile, DateTime.Now.ToString("s") + "\n" + ex, new UTF8Encoding(false));
                throw;
            }
        }

        internal static string SafeName(string title) =>
            string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    }
}
