using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CxPreflight.Core;
using CxPreflight.Core.Project;

namespace CxPreflight.UI
{
    /// <summary>One file on the Setup tab's project card.</summary>
    public sealed class ProjectFileVm
    {
        public ProjectFileVm(FileStatus s, bool current)
        {
            Name = s.File.Name + (current ? "  (this model)" : "");
            Role = FileRoles.Label(s.File.Role);
            ModelRecord? r = s.Record;
            Percent = s.File.Role != FileRoles.Exported ? "" : r == null ? "–" : r.Percent + "%";
            Detail = r == null
                ? (s.File.Kind == "ifc" ? "IFC" : "Not checked yet")
                : $"{r.Verdict} · {r.CheckedAt.Substring(0, Math.Min(10, r.CheckedAt.Length))} · {r.CheckedBy}";
            Colour = s.File.Role != FileRoles.Exported ? Colours.Muted : r == null || s.Stale ? Colours.Part : r.Ready ? Colours.Pass : Colours.Fail;
            Tip = string.Join("\n", new[] { s.File.Discipline.Length > 0 ? "Discipline " + s.File.Discipline : "", s.File.Block.Length > 0 ? "Block " + s.File.Block : "",
                s.File.Evidence.Count > 0 ? "Role set from: " + string.Join(", ", s.File.Evidence) : "",
                s.File.ConfirmedBy.Length > 0 ? "Confirmed by " + s.File.ConfirmedBy : "Role not confirmed yet",
                s.Stale && s.File.Role == FileRoles.Exported ? "Not checked in the last " + ProjectReadiness.StaleAfterDays + " days" : "" }.Where(x => x.Length > 0));
        }

        public string Name { get; }
        public string Role { get; }
        public string Percent { get; }
        public string Detail { get; }
        public string Colour { get; }
        public string Tip { get; }
    }

    /// <summary>
    /// P3: the project the model belongs to (the .cxproject folder), its readiness across files,
    /// the model's record, and the project log (K-67, K-68). File work runs off Revit's thread.
    /// </summary>
    public sealed partial class PanelViewModel
    {
        private readonly ProjectLog _log = new ProjectLog();
        private DispatcherTimer? _logTimer;
        private int _percent;
        private string? _projectRoot;
        private CxProject? _project;
        private ProjectFile? _projectFile;
        private DateTime _lastRecordWrite = DateTime.MinValue;
        private IReadOnlyCollection<string> _mandatory = Array.Empty<string>();
        private IReadOnlyDictionary<string, int> _byRule = new Dictionary<string, int>();
        private IReadOnlyList<string> _parameterNames = Array.Empty<string>();
        private IReadOnlyList<string> _classNames = Array.Empty<string>();

        public RelayCommand ProjectSetupCommand { get; private set; } = null!;

        private void InitProject()
        {
            ProjectSetupCommand = new RelayCommand(OpenProjectSetup);
            // Decision 13: events are held in memory and written while Revit is idle.
            _logTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(60) };
            _logTimer.Tick += (s, e) => FlushLog(final: false);
            _logTimer.Start();
        }

        // ── Header and project card ──────────────────────────────────────────

        private string _projectLabel = "";
        public string ProjectLabel { get => _projectLabel; private set => Set(ref _projectLabel, value); }

        private string _projectSummary = "";
        /// <summary>"Project 64% · 8 of 10 exported files checked", or why there is none.</summary>
        public string ProjectSummary { get => _projectSummary; private set => Set(ref _projectSummary, value); }

        private string _projectHeader = "";
        /// <summary>The header line under the file's own %: "Project 64%".</summary>
        public string ProjectHeader { get => _projectHeader; private set => Set(ref _projectHeader, value); }

        private string _projectNote = "Not in a project yet. Set one up to see readiness across files.";
        public string ProjectNote { get => _projectNote; private set => Set(ref _projectNote, value); }

        private string _projectSetupLabel = "Set up project";
        public string ProjectSetupLabel { get => _projectSetupLabel; private set => Set(ref _projectSetupLabel, value); }

        private IReadOnlyList<ProjectFileVm> _projectFiles = Array.Empty<ProjectFileVm>();
        public IReadOnlyList<ProjectFileVm> ProjectFiles { get => _projectFiles; private set => Set(ref _projectFiles, value); }

        private IReadOnlyList<CrossFileIssue> _projectIssues = Array.Empty<CrossFileIssue>();
        public IReadOnlyList<CrossFileIssue> ProjectIssues { get => _projectIssues; private set { if (Set(ref _projectIssues, value)) OnPropertyChanged(nameof(HasProjectIssues)); } }
        public bool HasProjectIssues => ProjectIssues.Count > 0;

        /// <summary>The fill bar's accepted segment: each blank rule (K-49) and how many blanks it accepted.</summary>
        private static string AcceptedTip(Core.Checks.FillBar f, CxProject? project)
        {
            var lines = new List<string> { $"Accepted blank · {f.Accepted:N0} ({f.Share(f.Accepted):P0})" };
            foreach (KeyValuePair<string, int> kv in f.ByRule.OrderByDescending(k => k.Value))
            {
                BlankRule? rule = project?.BlankRules.FirstOrDefault(r => r.Id == kv.Key);
                lines.Add($"{kv.Value:N0} · {(rule != null ? rule.Describe() : kv.Key)}");
            }
            return string.Join("\n", lines);
        }

        // ── After each run ───────────────────────────────────────────────────

        private void AfterRun(ModelSummary s, bool auto)
        {
            _percent = s.Report?.Stages.Percent ?? 0;
            _mandatory = s.MandatoryParameters;
            _byRule = s.Report?.Stages.Fill.ByRule ?? new Dictionary<string, int>();
            _parameterNames = s.ParameterAudit?.Rows.Where(r => !r.BuiltIn).Select(r => r.Name).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList()
                              ?? (IReadOnlyList<string>)Array.Empty<string>();
            _classNames = s.Report?.Results.FirstOrDefault(r => r.Id == "completeness")?.Rows.Select(r => r.Cells.Count > 0 ? r.Cells[0] : "")
                              .Select(c => c.Split('.')[0]).Where(c => c.StartsWith("Ifc", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).OrderBy(c => c, StringComparer.Ordinal).ToList()
                          ?? (IReadOnlyList<string>)Array.Empty<string>();
            _projectRoot = s.ProjectRoot;
            _project = s.Project;
            _projectFile = s.ProjectFile;
            _log.Activity(s.DocumentTitle, DateTime.Now);
            if (s.Report != null) _log.Run(s.DocumentTitle, auto, s.DurationMs, _percent, s.Report.Verdict, DateTime.Now);

            if (s.ProjectError != null)
            {
                ProjectLabel = "Project";
                ProjectNote = s.ProjectError;
                ProjectHeader = "";
                ProjectFiles = Array.Empty<ProjectFileVm>();
                ProjectIssues = Array.Empty<CrossFileIssue>();
                ProjectSetupLabel = "Set up project";
                return;
            }
            if (_project == null || _projectRoot == null)
            {
                ProjectLabel = "Project";
                ProjectNote = "Not in a project yet. Set one up to see readiness across files.";
                ProjectSummary = "";
                ProjectHeader = "";
                ProjectFiles = Array.Empty<ProjectFileVm>();
                ProjectIssues = Array.Empty<CrossFileIssue>();
                ProjectSetupLabel = "Set up project";
                return;
            }
            ProjectLabel = _project.Label;
            ProjectSetupLabel = "Project setup";
            ProjectNote = _projectFile == null ? "This model isn't in the project yet: add it in Project setup." : "";

            // The record: always after a manual run; after automatic re-checks at most every 5 minutes.
            ModelRecord? record = s.Record;
            IReadOnlyList<string>? guids = s.ExportGuids;
            bool write = record != null && (!auto || (DateTime.Now - _lastRecordWrite).TotalMinutes >= 5);
            if (write) _lastRecordWrite = DateTime.Now;
            string root = _projectRoot;
            CxProject project = _project;
            string current = s.DocumentTitle;
            _ = Task.Run(() =>
            {
                try { if (write) ProjectStore.WriteModel(root, record!, guids); }
                catch (Exception) { /* OneDrive busy or read-only: the next run tries again */ }
                List<ModelRecord> records = ProjectStore.LoadModels(root);
                return ProjectReadiness.Build(project, records, id => ProjectStore.LoadGuids(root, id), DateTime.Now);
            }).ContinueWith(t =>
            {
                if (t.IsFaulted || t.Result == null || _projectRoot != root) return;
                ProjectReadiness pr = t.Result;
                ProjectSummary = pr.Summary;
                ProjectHeader = pr.Percent == null ? "" : $"Project {pr.Percent}%";
                ProjectFiles = pr.Files.Select(f => new ProjectFileVm(f, _projectFile != null && f.File.Id == _projectFile.Id)).ToList();
                ProjectIssues = pr.Issues;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ── Project setup ────────────────────────────────────────────────────

        private async void OpenProjectSetup()
        {
            try
            {
                CxProject? project = null;
                if (_projectRoot != null)
                {
                    try { project = await Task.Run(() => ProjectStore.Load(_projectRoot)); }
                    catch (Exception ex) { MessageBox.Show("The project file couldn't be read: " + ex.Message, "RSP CX Preflight"); return; }
                }
                var vm = new ProjectSetupViewModel(_host, _projectRoot, project, _lastTitle, _parameterNames, _classNames, _mandatory, _byRule, _log);
                var window = new ProjectSetupWindow(vm);
                Window? main = Application.Current?.MainWindow;
                if (main != null && main.IsVisible) window.Owner = main;
                else
                {
                    // Revit's main window isn't a WPF window: own the dialog by its handle instead.
                    try { _ = new System.Windows.Interop.WindowInteropHelper(window) { Owner = Process.GetCurrentProcess().MainWindowHandle }; }
                    catch (Exception) { }
                }
                if (window.ShowDialog() == true && _lastTitle.Length > 0) await RunChecksAsync();
            }
            catch (Exception ex) { StatusText = "Project setup failed: " + ex.Message; }
        }

        // ── The log ──────────────────────────────────────────────────────────

        /// <summary>Writes the held events to the project log; quietly keeps them if the write fails (decision 13).</summary>
        public void FlushLog(bool final)
        {
            DateTime now = DateTime.Now;
            if (final) _log.EndSession(now); else _log.Tick(now);
            string? root = _projectRoot;
            if (root == null || _projectFile == null) { _log.Take(now); return; }   // not in a project: nothing is logged
            List<string> lines = _log.Take(now);
            if (lines.Count == 0) return;
            string user = Environment.UserName;
            void Write()
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    ProjectStore.AppendLog(root, user, now, lines);
                    _log.Overhead(clock.Elapsed.TotalMilliseconds, lines.Count);
                }
                catch (Exception) { _log.Requeue(lines); }
            }
            if (final) Write(); else Task.Run(Write);
        }

        /// <summary>The ribbon's Project Log button: opens the log folder; returns a message when there's none.</summary>
        public string? OpenLogFolder()
        {
            FlushLog(final: false);
            if (_projectRoot == null) return "This model isn't in a project yet. Set one up with Project Setup; the log is kept in the project folder.";
            string dir = ProjectStore.LogFolder(_projectRoot);
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
                return null;
            }
            catch (Exception ex) { return "Couldn't open " + dir + ": " + ex.Message; }
        }
    }
}
