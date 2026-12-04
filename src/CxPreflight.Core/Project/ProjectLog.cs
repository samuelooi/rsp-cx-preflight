using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Json;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// The project log (decision 11, K-68): runs, fixes, value edits and each person's active minutes.
    /// Events are held in memory and written while Revit is idle (decision 13); a failed write is
    /// dropped silently rather than slowing Revit or showing an error.
    /// </summary>
    public sealed class ProjectLog
    {
        private readonly object _gate = new object();
        private readonly List<string> _pending = new List<string>();

        // The open session: one per person, file and sitting; closed after SessionGapMinutes idle.
        public const int SessionGapMinutes = 15;
        private string _sessionFile = "";
        private DateTime _sessionStart;
        private DateTime _lastActivity;
        private readonly HashSet<long> _activeMinutes = new HashSet<long>();
        private readonly Dictionary<string, int> _panelWrites = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _revitEdits = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>Time spent writing the log, for the overhead event (target under 5 ms per event).</summary>
        private double _overheadMs;
        private int _overheadEvents;

        public int Pending { get { lock (_gate) return _pending.Count; } }

        /// <summary>Someone did something in this file (an edit, a selection, a panel action): counts the minute.</summary>
        public void Activity(string file, DateTime now)
        {
            lock (_gate)
            {
                if (_sessionFile.Length > 0 && (_sessionFile != file || (now - _lastActivity).TotalMinutes > SessionGapMinutes)) CloseSession(now);
                if (_sessionFile.Length == 0) { _sessionFile = file; _sessionStart = now; }
                _lastActivity = now;
                _activeMinutes.Add(now.Ticks / TimeSpan.TicksPerMinute);
            }
        }

        /// <summary>Values written from the panel (Inspect, fill by type), by IFC class or category.</summary>
        public void PanelWrites(string file, string category, int count, DateTime now)
        {
            Activity(file, now);
            lock (_gate) _panelWrites[category] = _panelWrites.TryGetValue(category, out int n) ? n + count : count;
        }

        /// <summary>Elements edited in Revit itself (from DocumentChanged), by category.</summary>
        public void RevitEdits(string file, IReadOnlyDictionary<string, int> byCategory, DateTime now)
        {
            Activity(file, now);
            lock (_gate)
                foreach (var kv in byCategory) _revitEdits[kv.Key] = _revitEdits.TryGetValue(kv.Key, out int n) ? n + kv.Value : kv.Value;
        }

        public void Run(string file, bool auto, long durationMs, int percent, string verdict, DateTime now) =>
            Add(now, "run", file, new Dictionary<string, object?>
            {
                ["kind"] = auto ? "auto" : "manual",
                ["durationMs"] = (double)durationMs,
                ["percent"] = (double)percent,
                ["verdict"] = verdict,
            });

        public void Fix(string file, string action, int elements, int before, int after, string message, DateTime now) =>
            Add(now, "fix", file, new Dictionary<string, object?>
            {
                ["action"] = action,
                ["elements"] = (double)elements,
                ["percentBefore"] = (double)before,
                ["percentAfter"] = (double)after,
                ["message"] = message,
            });

        /// <summary>Project setup changes, blank rules and optional parameters (K-49: rules are logged).</summary>
        public void Setup(string file, string what, DateTime now) =>
            Add(now, "setup", file, new Dictionary<string, object?> { ["what"] = what });

        public void Add(DateTime now, string type, string file, IDictionary<string, object?> data)
        {
            data["t"] = now.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture);
            data["type"] = type;
            data["file"] = file;
            string line = MiniJson.Write(data);
            lock (_gate) _pending.Add(line);
        }

        /// <summary>Closes the session when it has gone quiet (call before a flush).</summary>
        public void Tick(DateTime now)
        {
            lock (_gate)
                if (_sessionFile.Length > 0 && (now - _lastActivity).TotalMinutes > SessionGapMinutes) CloseSession(now);
        }

        /// <summary>Closes the open session now (Revit closing, project switch).</summary>
        public void EndSession(DateTime now)
        {
            lock (_gate) if (_sessionFile.Length > 0) CloseSession(now);
        }

        private void CloseSession(DateTime now)
        {
            var data = new Dictionary<string, object?>
            {
                ["start"] = _sessionStart.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
                ["end"] = _lastActivity.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
                ["activeMinutes"] = (double)_activeMinutes.Count,
                ["panelWrites"] = _panelWrites.ToDictionary(kv => kv.Key, kv => (object?)(double)kv.Value),
                ["revitEdits"] = _revitEdits.ToDictionary(kv => kv.Key, kv => (object?)(double)kv.Value),
            };
            data["t"] = now.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture);
            data["type"] = "session";
            data["file"] = _sessionFile;
            _pending.Add(MiniJson.Write(data));
            _sessionFile = "";
            _activeMinutes.Clear();
            _panelWrites.Clear();
            _revitEdits.Clear();
        }

        /// <summary>Takes the pending lines (and an overhead event every 50 writes) for the caller to append.</summary>
        public List<string> Take(DateTime now)
        {
            lock (_gate)
            {
                if (_overheadEvents >= 50)
                {
                    var o = new Dictionary<string, object?>
                    {
                        ["t"] = now.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
                        ["type"] = "overhead",
                        ["events"] = (double)_overheadEvents,
                        ["msPerEvent"] = Math.Round(_overheadMs / _overheadEvents, 3),
                    };
                    _pending.Add(MiniJson.Write(o));
                    _overheadMs = 0;
                    _overheadEvents = 0;
                }
                var lines = new List<string>(_pending);
                _pending.Clear();
                return lines;
            }
        }

        /// <summary>Puts lines back after a failed write, so the next idle moment tries again (capped).</summary>
        public void Requeue(List<string> lines)
        {
            lock (_gate)
            {
                _pending.InsertRange(0, lines);
                if (_pending.Count > 5000) _pending.RemoveRange(0, _pending.Count - 5000);
            }
        }

        public void Overhead(double ms, int events)
        {
            lock (_gate)
            {
                _overheadMs += ms;
                _overheadEvents += events;
            }
        }
    }

    /// <summary>What Revit shows about one file of the project, for pre-setting its role (K-40).</summary>
    public sealed class FileEvidence
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
        /// <summary>The open model itself, or a Revit link in it.</summary>
        public bool IsLink { get; set; }
        /// <summary>False when a link isn't loaded, so nothing could be read from it.</summary>
        public bool Loaded { get; set; } = true;
        public bool HasIfcView { get; set; }
        public bool HasRspSetup { get; set; }
        public int StoredIfcGuids { get; set; }
        public int BuildingStoreys { get; set; }
    }

    /// <summary>K-07, K-40, K-41: discipline and block from the file name; the role pre-set from the evidence.</summary>
    public static class FileSetup
    {
        private static readonly string[] NotExportedWords = { "DATUM", "XXXX", "OUTDATED" };

        /// <summary>The file name's discipline code (AR, ST, ME…), as written.</summary>
        public static string DisciplineCode(string name)
        {
            string[] f = (name ?? "").Split('-');
            return f.Length >= 3 ? f[2].Trim().ToUpperInvariant() : "";
        }

        /// <summary>"BLK6" from "ABCD-RSP-AR-BIM-BLK6-XX-906000"; "" when no block code.</summary>
        public static string Block(string name)
        {
            foreach (string part in (name ?? "").ToUpperInvariant().Split('-', '_', ' '))
                if (part.Length > 3 && part.StartsWith("BLK", StringComparison.Ordinal)) return part;
            foreach (string part in (name ?? "").ToUpperInvariant().Split('-', '_', ' '))
                if (part == "SITE") return "SITE";
            return "";
        }

        /// <summary>The role to pre-set and why (K-40); the discipline lead then confirms it (K-41).</summary>
        public static (string Role, List<string> Evidence) Preset(FileEvidence e)
        {
            var why = new List<string>();
            string upper = (e.Name ?? "").ToUpperInvariant();
            if (upper.Contains("DATUM")) { why.Add("name says DATUM"); return (FileRoles.Datum, why); }
            string? word = NotExportedWords.FirstOrDefault(w => upper.Contains(w));
            if (word != null) { why.Add("name says " + word); return (FileRoles.Reference, why); }
            if (!e.Loaded) { why.Add("link not loaded: confirm"); return (FileRoles.Reference, why); }
            if (e.HasIfcView) why.Add("has an \"IFC\" 3D view");
            if (e.HasRspSetup) why.Add("has the RSP export setup");
            if (e.StoredIfcGuids > 0) why.Add($"{e.StoredIfcGuids:N0} stored IfcGUIDs (exported before)");
            if (why.Count > 0) return (FileRoles.Exported, why);
            why.Add("no sign of IFC export");
            return (FileRoles.Reference, why);
        }

        public static ProjectFile NewFile(CxProject p, FileEvidence e)
        {
            var (role, why) = Preset(e);
            string name = Rules.FileSettingsStore.ModelKey(e.Name);
            var f = new ProjectFile
            {
                Id = p.NextFileId(),
                Name = name,
                Kind = "revit",
                Path = e.Path,
                Discipline = DisciplineCode(name),
                Block = Block(name),
                Role = role,
            };
            f.Evidence.AddRange(why);
            return f;
        }
    }
}
