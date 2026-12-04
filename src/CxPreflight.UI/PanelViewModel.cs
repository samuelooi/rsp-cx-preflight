using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CxPreflight.Core;
using CxPreflight.Core.Checks;
using CxPreflight.Core.Rules;

namespace CxPreflight.UI
{
    internal static class Colours
    {
        public const string Pass = "#6CC48A";
        public const string Part = "#E2B455";
        public const string Fail = "#E5736B";
        public const string Info = "#8FB8E0";
        public const string Muted = "#9AA4B1";
        public const string Accepted = "#6FA3D6";
        public const string Track = "#353B45";

        public static string Of(CheckStatus s) => s switch
        {
            CheckStatus.Fail => Fail,
            CheckStatus.Warn => Part,
            CheckStatus.Info => Info,
            _ => Pass,
        };
    }

    /// <summary>One part of the fill bar: filled, accepted blank or missing (K-50).</summary>
    public sealed class SegmentVm : ISegment
    {
        public SegmentVm(string name, double weight, string colour, string tip)
        {
            Name = name;
            Weight = weight;
            Colour = colour;
            Tip = tip;
        }

        public string Name { get; }
        public double Weight { get; }
        public string Colour { get; }
        public string Tip { get; }
    }

    /// <summary>A stage chip in the header.</summary>
    public sealed class StageChipVm
    {
        public StageChipVm(int n, Stage s, bool current)
        {
            Text = $"{n} {s.Name}" + (s.Done ? " ✓" : s.Open > 0 ? $" · {s.Open}" : "");
            Colour = s.Done ? Colours.Pass : current ? Colours.Part : Colours.Muted;
            Tip = s.Done ? s.Name + ": done" : s.Name + ": " + string.Join("; ", s.Items.Where(i => i.Status == CheckStatus.Fail).Select(i => i.Name));
        }

        public string Text { get; }
        public string Colour { get; }
        public string Tip { get; }
    }

    /// <summary>A level the user can tick to rename (A-09: only after the user confirms).</summary>
    public sealed class ChoiceVm : ObservableObject
    {
        public ChoiceVm(string key, string text, string label)
        {
            Key = key;
            Text = text;
            Label = label;
        }

        public string Key { get; }
        /// <summary>The value the fix uses (the new name).</summary>
        public string Text { get; }
        public string Label { get; }
        private bool _isChecked = true;
        public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    }

    /// <summary>A stage item or a warning, with its action (K-51).</summary>
    public sealed class StageItemVm : ObservableObject
    {
        public StageItemVm(StageItem item)
        {
            Item = item;
            Choices = item.Fix == FixKind.RenameLevels
                ? item.Data.Select(kv => new ChoiceVm(kv.Key, kv.Value, item.Labels.TryGetValue(kv.Key, out string? l) ? l : kv.Value)).ToList()
                : (IReadOnlyList<ChoiceVm>)Array.Empty<ChoiceVm>();
        }

        public StageItem Item { get; }
        public string Name => Item.Name;
        public string Detail => Item.Detail;
        /// <summary>The longer explanation, as a tooltip. Knowledge-base ids are never shown (K-55).</summary>
        public string? More => Item.More.Length > 0 ? Item.More : null;
        public string Colour => Colours.Of(Item.Status);
        public string State => Item.Status switch
        {
            CheckStatus.Fail => "To do",
            CheckStatus.Warn => "Warning",
            CheckStatus.Info => "Not checked",
            _ => "Done",
        };
        public bool HasFix => Item.HasFix;
        public string FixLabel => Item.FixLabel;
        public IReadOnlyList<ChoiceVm> Choices { get; }
        public bool HasChoices => Choices.Count > 0;
        /// <summary>Category → family type (classification); empty for other items.</summary>
        public IReadOnlyList<BreakdownGroupVm> Groups => _groups ??= Item.Breakdown.Select(g => new BreakdownGroupVm(g)).ToList();
        private IReadOnlyList<BreakdownGroupVm>? _groups;
        public bool HasGroups => Item.Breakdown.Count > 0;

        private string _result = "";
        public string Result { get => _result; set { if (Set(ref _result, value)) OnPropertyChanged(nameof(HasResult)); } }
        public bool HasResult => Result.Length > 0;
    }

    public sealed class BreakdownGroupVm
    {
        public BreakdownGroupVm(BreakdownGroup g)
        {
            Title = $"{g.Name}  ·  {g.Count:N0}";
            Rows = g.Rows.Select(r => new BreakdownRowVm(r)).ToList();
        }

        public string Title { get; }
        public IReadOnlyList<BreakdownRowVm> Rows { get; }
    }

    public sealed class BreakdownRowVm
    {
        public BreakdownRowVm(BreakdownRow r)
        {
            Label = r.Label;
            Note = $"{r.Ids.Count:N0} · {r.Note}";
            Ids = r.Ids;
        }

        public string Label { get; }
        public string Note { get; }
        public IReadOnlyList<long> Ids { get; }
    }

    public sealed class StageVm
    {
        public StageVm(int n, Stage s, bool current)
        {
            Title = $"{n}. {s.Name}";
            State = s.Done ? "Done" : current ? "Current stage" : "Later";
            Colour = s.Done ? Colours.Pass : current ? Colours.Part : Colours.Muted;
            Items = s.Items.Select(i => new StageItemVm(i)).ToList();
        }

        public string Title { get; }
        public string State { get; }
        public string Colour { get; }
        public IReadOnlyList<StageItemVm> Items { get; }
    }

    public sealed class LevelVm
    {
        public LevelVm(LevelInfo l)
        {
            Name = l.Name;
            Elevation = (l.ElevationMm / 1000).ToString("+0.000;-0.000", CultureInfo.InvariantCulture);
            IsBuildingStory = l.IsBuildingStory;
        }

        public string Name { get; }
        public string Elevation { get; }
        public bool IsBuildingStory { get; }
        public string Mark => IsBuildingStory ? "Building Story" : "Not a storey";
    }

    /// <summary>One row of the CX parameter audit in the Parameters tab.</summary>
    public sealed class ParamRowVm
    {
        public ParamRowVm(AuditRow r)
        {
            Name = r.Name;
            Status = r.Status == AuditStatus.Fail ? "Missing" : r.Status == AuditStatus.Warn ? "Partial" : "OK";
            Colour = r.Status == AuditStatus.Fail ? Colours.Fail : r.Status == AuditStatus.Warn ? Colours.Part : Colours.Pass;
            Detail = r.Status == AuditStatus.Fail
                ? "Not in the project · used by " + r.UsedBy
                : r.BuiltIn
                    ? "Revit built-in parameter · nothing to load"
                    : r.Status == AuditStatus.Warn
                        ? $"{r.Binding} · not bound to {MissingText(r)}"
                        : $"{r.Binding} · {(r.Shared == "Yes" ? "shared" : "project parameter")}";
            // RSP CX Mapping's RSP_DataCategory, as guidance on where to fill it (never a failure).
            if (r.ExcelKind.Length > 0 && !r.BuiltIn && r.ExcelKind != r.Binding)
                Detail += $" · Excel: {r.ExcelKind}";
            Edition = r.Editions;
            GuidNote = r.GuidNote ?? "";
        }

        /// <summary>Excel categories first, then those only model elements need, marked "(in model)".</summary>
        private static string MissingText(AuditRow r)
        {
            var model = new HashSet<string>(r.MissingFromModel.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries));
            return string.Join(", ", r.MissingCategories.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)
                .OrderBy(c => model.Contains(c) ? 1 : 0)
                .Select(c => model.Contains(c) ? c + " (in model)" : c));
        }

        public string Edition { get; }
        public string GuidNote { get; }
        public bool HasGuidNote => GuidNote.Length > 0;
        public string Name { get; }
        public string Status { get; }
        public string Colour { get; }
        public string Detail { get; }
    }

    /// <summary>A discipline tick box in the Parameters tab.</summary>
    public sealed class DisciplineVm : ObservableObject
    {
        public DisciplineVm(string name, bool on)
        {
            Name = name;
            _isChecked = on;
        }

        public string Name { get; }
        private bool _isChecked;
        public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    }

    /// <summary>One row of a check's table, flattened for display, with its elements to show.</summary>
    public sealed class CheckRowVm
    {
        public CheckRowVm(CheckResult c, CheckRow r)
        {
            bool hasStatus = c.Columns.Count > 0 && c.Columns[0] == "Status";
            Colour = hasStatus ? Colours.Of(r.Status) : Colours.Muted;
            (Text, Sub) = Format(c.Id, r.Cells);
            Ids = r.Ids;
            Elements = r.Ids.Count > 0 ? $"{r.Ids.Count:N0} elements" : "";
        }

        private static string At(IReadOnlyList<string> c, int i) => i < c.Count ? c[i] : "";

        /// <summary>Each check's cells as a title and one plain line, instead of a run of bare numbers.</summary>
        private static (string, string) Format(string check, IReadOnlyList<string> c)
        {
            switch (check)
            {
                case "completeness":
                    // IFC class, elements, required, filled, not required, blank, not bound, complete, most missed
                    int.TryParse(At(c, 5), out int blank);
                    int.TryParse(At(c, 6), out int unbound);
                    string missing = string.Join(", ", new[] { blank > 0 ? $"{blank:N0} empty" : "", unbound > 0 ? $"{unbound:N0} parameter not loaded" : "" }.Where(s => s.Length > 0));
                    int.TryParse(At(c, 2), out int req);
                    int.TryParse(At(c, 3), out int fil);
                    return ($"{At(c, 0)} · {(req > 0 ? 100 * fil / req : 100)}% filled",
                        $"{At(c, 1)} elements · {At(c, 3)} of {At(c, 2)} values filled" + (missing.Length > 0 ? " · missing: " + missing : "")
                        + (At(c, 8).Length > 0 ? "\nMost missed: " + At(c, 8) : ""));
                case "values":
                    return ($"{At(c, 0)} = \"{At(c, 1)}\"", $"Expected {At(c, 2)} · {At(c, 3)}");
                case "agency":
                    return ($"{At(c, 0)} · {At(c, 5)}", $"{At(c, 2)} of {At(c, 1)} values valid · {At(c, 3)} missing · {At(c, 4)} invalid");
                case "mapping":
                    return (At(c, 2), $"{At(c, 0)} · exports as {At(c, 3)}");
                case "export":
                    return (At(c, 1) + (At(c, 2) == "Yes" ? " (CX)" : ""), At(c, 0));
                case "export_settings":
                    return (At(c, 1), At(c, 3) == "match" ? "Matches" : $"{At(c, 3)} → {At(c, 2)}");
                case "guid":
                    return (At(c, 0), At(c, 1) == "-" ? "" : At(c, 1));
                default:
                    return (At(c, 0), string.Join(" · ", c.Skip(1).Where(s => s.Length > 0 && !int.TryParse(s, out _))));
            }
        }

        public string Colour { get; }
        public string Text { get; }
        public string Sub { get; }
        public bool HasSub => Sub.Length > 0;
        public IReadOnlyList<long> Ids { get; }
        public bool CanShow => Ids.Count > 0;
        public string Elements { get; }
    }

    /// <summary>One check in the Compliance tab: headline, then its rows when expanded.</summary>
    public sealed class CheckVm
    {
        private const int MaxRows = 60;

        public CheckVm(CheckResult c)
        {
            Title = c.Title;
            Headline = c.Id == "completeness" && c.Count("slots") > 0
                ? Filled(c)
                : c.Headline;
            Status = CheckResult.StatusText(c.Status).ToUpperInvariant();
            Colour = Colours.Of(c.Status);
            Rows = c.Rows.Take(MaxRows).Select(r => new CheckRowVm(c, r)).ToList();
            More = c.Rows.Count > MaxRows ? $"… and {c.Rows.Count - MaxRows} more rows" : "";
            Notes = string.Join("\n", c.Notes);
        }

        /// <summary>Filled values only: the pyRevit "not required" marks no longer count (K-54).</summary>
        private static string Filled(CheckResult c)
        {
            int filled = c.Rows.Sum(r => int.TryParse(r.Cells.Count > 3 ? r.Cells[3] : "", out int n) ? n : 0);
            double slots = c.Count("slots");
            return $"{100.0 * filled / slots:0}% filled · {filled:N0} of {slots:N0} values · {c.Count("classes"):0} IFC classes";
        }

        public string Title { get; }
        public string Headline { get; }
        public string Status { get; }
        public string Colour { get; }
        public IReadOnlyList<CheckRowVm> Rows { get; }
        public string More { get; }
        public string Notes { get; }
        public bool HasNotes => Notes.Length > 0;
    }

    /// <summary>One CX value in Inspect, editable in place.</summary>
    public sealed class InspectValueVm : ObservableObject
    {
        public InspectValueVm(InspectValue v)
        {
            Source = v;
            _value = v.Value;
        }

        public InspectValue Source { get; }
        public string Name => Source.Name;
        public IReadOnlyList<string> Accepted => Source.Accepted;
        public bool CanEdit => !Source.ReadOnly && Source.State != "unbound";
        public string Where => Source.State == "unbound" ? "not loaded" : Source.OnType ? "type" : "instance";
        public string Hint => string.Join(" · ", new[] { Source.Hint, Source.Agencies }.Where(s => s.Length > 0));
        public string Colour => Source.State == "unbound" || Source.State == "blank" ? Colours.Fail : Source.Problem != null ? Colours.Part : Colours.Pass;
        public string Problem => Source.Problem ?? "";
        public bool HasProblem => Problem.Length > 0;

        private string _value;
        public string Value { get => _value; set { if (Set(ref _value, value ?? "")) OnPropertyChanged(nameof(Dirty)); } }
        public bool Dirty => _value != Source.Value;

        private string _message = "";
        public string Message { get => _message; set { if (Set(ref _message, value)) OnPropertyChanged(nameof(HasMessage)); } }
        public bool HasMessage => Message.Length > 0;
    }

    /// <summary>
    /// State behind the sidebar: the stages and fill bar (K-52, K-50), warnings with their fixes,
    /// the checks, Inspect, the CX parameter audit and the A-04 pick-and-fill. Every number comes
    /// from a check run in Core; every model change goes through the host.
    /// </summary>
    public sealed partial class PanelViewModel : ObservableObject
    {
        public const int SetupTab = 0, ParametersTab = 1, FillTab = 2, WarningsTab = 3, IssuesTab = 4, GuideTab = 5, FeedbackTab = 6;

        /// <summary>Decision 5: small edits re-check by themselves only when a full run is this quick.</summary>
        public const long AutoRecheckMs = 1000;
        public const int AutoRecheckMaxChanges = 50;

        private readonly IPreflightHost _host;
        private readonly DispatcherTimer _autoTimer;
        private readonly DispatcherTimer _inspectTimer;

        public PanelViewModel(IPreflightHost host)
        {
            _host = host;
            _host.ModelChanged += OnModelChanged;
            _host.SelectionChanged += OnSelectionChanged;
            RunChecksCommand = new AsyncCommand(RunChecksAsync);
            GetStartedCommand = new AsyncCommand(RunChecksAsync);
            DismissStaleCommand = new RelayCommand(() => IsStale = false);
            OpenGuideCommand = new RelayCommand(() => SelectedTab = GuideTab);
            OpenFeedbackCommand = new RelayCommand(() => SelectedTab = FeedbackTab);
            ApplyScopeCommand = new AsyncCommand(ApplyScopeAsync);
            ResetScopeCommand = new AsyncCommand(ResetScopeAsync);
            AddParametersCommand = new AsyncCommand(() => _paramItem != null ? FixAsync(new StageItemVm(_paramItem)) : Task.CompletedTask);
            FixCommand = new ItemCommand<StageItemVm>(FixAsync);
            ShowRowCommand = new ItemCommand<CheckRowVm>(r => ShowAsync(r.Ids));
            SelectTypeCommand = new ItemCommand<BreakdownRowVm>(r => ShowAsync(r.Ids));
            InspectCommand = new AsyncCommand(InspectAsync);
            SaveValueCommand = new ItemCommand<InspectValueVm>(SaveValueAsync);
            SaveTypesCommand = new AsyncCommand(SaveTypesAsync);
            DiscardTypesCommand = new RelayCommand(() => _ = LoadTypesAsync());
            FillSelectedCommand = new ItemCommand<System.Collections.IList>(FillSelectedAsync);
            DisciplineOptions = Disciplines.All.Select(d => new DisciplineVm(d, false)).ToList();
            InitProject();
            _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _autoTimer.Tick += async (s, e) => { _autoTimer.Stop(); await RunChecksAsync(auto: true); };
            _inspectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _inspectTimer.Tick += async (s, e) => { _inspectTimer.Stop(); await InspectAsync(); };
        }

        public AsyncCommand RunChecksCommand { get; }
        public AsyncCommand GetStartedCommand { get; }

        private bool _showWelcome = true;
        /// <summary>The Get started screen, shown when the sidebar opens until the first run starts.</summary>
        public bool ShowWelcome { get => _showWelcome; private set => Set(ref _showWelcome, value); }
        public string WelcomeModel => "Runs every check on the active model. Nothing in the model changes.";
        public RelayCommand DismissStaleCommand { get; }
        public ItemCommand<StageItemVm> FixCommand { get; }
        public ItemCommand<CheckRowVm> ShowRowCommand { get; }
        public ItemCommand<BreakdownRowVm> SelectTypeCommand { get; }

        private int _selectedTab;
        public int SelectedTab
        {
            get => _selectedTab;
            set
            {
                if (!Set(ref _selectedTab, value)) return;
                if (value == FillTab)
                {
                    PickWorstGroup();
                    _ = InspectAsync();
                }
            }
        }

        // ── Header (K-52) ────────────────────────────────────────────────────

        private string _documentTitle = "No model checked yet";
        public string DocumentTitle { get => _documentTitle; private set => Set(ref _documentTitle, value); }

        private string _headline = "Not checked";
        /// <summary>The current stage, or Ready.</summary>
        public string Headline { get => _headline; private set => Set(ref _headline, value); }

        private string _verdict = "NOT CHECKED";
        public string Verdict { get => _verdict; private set => Set(ref _verdict, value); }

        private string _verdictColour = "#353B45";
        public string VerdictColour { get => _verdictColour; private set => Set(ref _verdictColour, value); }

        private string _score = "";
        /// <summary>K-63: the weighted readiness score, e.g. "72%"; empty before a run.</summary>
        public string Score { get => _score; private set => Set(ref _score, value); }

        private string? _scoreTip;
        public string? ScoreTip { get => _scoreTip; private set => Set(ref _scoreTip, value); }

        public RelayCommand OpenGuideCommand { get; }
        public RelayCommand OpenFeedbackCommand { get; }

        private IReadOnlyList<StageChipVm> _chips = Array.Empty<StageChipVm>();
        public IReadOnlyList<StageChipVm> Chips { get => _chips; private set => Set(ref _chips, value); }

        private IReadOnlyList<SegmentVm> _segments = new[] { new SegmentVm("", 1, Colours.Track, "Run the checks") };
        public IReadOnlyList<SegmentVm> Segments { get => _segments; private set => Set(ref _segments, value); }

        private string _fillText = "Run the checks to see what is filled.";
        public string FillText { get => _fillText; private set => Set(ref _fillText, value); }

        // ── Readiness tab ────────────────────────────────────────────────────

        private IReadOnlyList<StageVm> _stages = Array.Empty<StageVm>();
        public IReadOnlyList<StageVm> Stages
        {
            get => _stages;
            private set
            {
                if (!Set(ref _stages, value)) return;
                OnPropertyChanged(nameof(ReadyStages));
                OnPropertyChanged(nameof(FillStages));
            }
        }
        /// <summary>Stage 1, on the Readiness tab.</summary>
        public IReadOnlyList<StageVm> ReadyStages => _stages.Take(1).ToList();
        /// <summary>Classification and Filling, on the Fill tab.</summary>
        public IReadOnlyList<StageVm> FillStages => _stages.Skip(1).ToList();

        private StageItemVm? _next;
        public StageItemVm? Next { get => _next; private set { if (Set(ref _next, value)) OnPropertyChanged(nameof(HasNextStep)); } }
        public bool HasNextStep => Next != null;

        private string _nextTitle = "";
        public string NextTitle { get => _nextTitle; private set => Set(ref _nextTitle, value); }

        // ── Warnings and Compliance tabs ─────────────────────────────────────

        private IReadOnlyList<StageItemVm> _warnings = Array.Empty<StageItemVm>();
        public IReadOnlyList<StageItemVm> Warnings { get => _warnings; private set { if (Set(ref _warnings, value)) OnPropertyChanged(nameof(WarningsText)); } }
        public string WarningsText => Warnings.Count == 0
            ? "No warnings."
            : $"{Warnings.Count} warnings. They don't block a stage.";

        private IReadOnlyList<CheckVm> _checks = Array.Empty<CheckVm>();
        public IReadOnlyList<CheckVm> Checks { get => _checks; private set => Set(ref _checks, value); }

        // ── Parameters tab ───────────────────────────────────────────────────

        private IReadOnlyList<ParamRowVm> _paramRows = Array.Empty<ParamRowVm>();
        public IReadOnlyList<ParamRowVm> ParamRows { get => _paramRows; private set => Set(ref _paramRows, value); }

        private string _paramSummary = "Run the checks to audit the CX parameters.";
        public string ParamSummary { get => _paramSummary; private set => Set(ref _paramSummary, value); }

        public AsyncCommand AddParametersCommand { get; }
        private InjectionPlan? _plan;
        private StageItem? _paramItem;

        private bool _canAddParameters;
        public bool CanAddParameters { get => _canAddParameters; private set => Set(ref _canAddParameters, value); }

        private string _addParametersText = "";
        public string AddParametersText { get => _addParametersText; private set => Set(ref _addParametersText, value); }

        private string _addParametersDetail = "";
        public string AddParametersDetail { get => _addParametersDetail; private set => Set(ref _addParametersDetail, value); }

        private string _injectionText = "";
        public string InjectionText { get => _injectionText; private set => Set(ref _injectionText, value); }

        private string _rulesText = "";
        public string RulesText { get => _rulesText; private set => Set(ref _rulesText, value); }

        // ── Fixes (K-51) ─────────────────────────────────────────────────────

        private string _lastTitle = "";

        /// <summary>
        /// Runs an item's action. A fix that changes the model says what it will change and asks
        /// first; it is one Undo; the checks run again after it. Guided actions just run.
        /// </summary>
        private async Task FixAsync(StageItemVm vm)
        {
            StageItem item = vm.Item;
            if (item.Fix == FixKind.OpenFill)
            {
                SelectedTab = FillTab;
                PickWorstGroup();
                return;
            }
            var req = new FixRequest { Kind = item.Fix, DocumentTitle = _lastTitle, Ids = item.Ids, Url = item.Url, Data = new Dictionary<string, string>(item.Data, StringComparer.Ordinal) };
            string confirm;
            switch (item.Fix)
            {
                case FixKind.RepairParameters:
                    if (_plan == null || _plan.IsEmpty) { vm.Result = "Nothing to add: run the checks again."; return; }
                    req.Plan = _plan;
                    confirm = _plan.Describe() + "\n\nParameters come from the " + CopEditions.Label(_plan.Edition)
                              + " SPT file (same GUIDs as the IFC+SG Shared Parameters Tool); categories from RSP CX Mapping.xlsx.";
                    break;
                case FixKind.RenameLevels:
                    var picked = vm.Choices.Where(c => c.IsChecked).ToList();
                    if (picked.Count == 0) { vm.Result = "Tick the levels to rename."; return; }
                    req.Data = picked.ToDictionary(c => c.Key, c => c.Text, StringComparer.Ordinal);
                    confirm = $"Rename {picked.Count} levels? Views keep their names.";
                    break;
                case FixKind.CreateExportView:
                    confirm = $"Create the 3D view \"{ModelFacts.RequiredExportView}\"?";
                    break;
                case FixKind.FixExportView:
                    confirm = "In the IFC view: switch the hidden CX categories back on, show hidden worksets, and set the phase if elements are in a later phase. The section box is left alone.\n\n" + item.Detail;
                    break;
                case FixKind.ResetExportSettings:
                    confirm = item.Detail + "\n\nReset these settings to the RSP standard? The property set file path is left as it is.";
                    break;
                case FixKind.RepairGuids:
                    confirm = item.Detail + "\n\nGive each copy its own IfcGUID?";
                    break;
                default:
                    confirm = "";
                    break;
            }
            if (confirm.Length > 0)
            {
                var answer = MessageBox.Show(confirm + "\n\nOne Undo takes it back. Elements someone else owns are skipped and listed.",
                    "RSP CX Preflight: " + item.FixLabel.TrimEnd('…'), MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (answer != MessageBoxResult.OK) return;
            }
            try
            {
                int before = _percent;
                FixResult? r = await _host.ApplyFixAsync(req);
                if (r == null) { StatusText = "Open a model first."; return; }
                if (r.Changed) await RunChecksAsync();
                if (r.Changed || item.Fix != FixKind.ShowElements) _log.Fix(_lastTitle, item.Fix.ToString(), item.Ids.Count, before, _percent, r.Message, DateTime.Now);
                // The run rebuilt the items; show the result on the new one (same id) and on the card.
                StageItemVm target = Find(item.Id) ?? vm;
                target.Result = r.Message;
                if (item.Fix == FixKind.RepairParameters) InjectionText = r.Message;
                if (!r.Changed && r.Message.Length > 0 && confirm.Length == 0) StatusText = r.Message;
            }
            catch (Exception ex)
            {
                vm.Result = "Couldn't do it: " + ex.Message;
            }
        }

        private StageItemVm? Find(string id) =>
            Stages.SelectMany(s => s.Items).Concat(Warnings).FirstOrDefault(i => i.Item.Id == id);

        private async Task ShowAsync(IReadOnlyList<long> ids)
        {
            FixResult? r = await _host.ApplyFixAsync(new FixRequest { Kind = FixKind.ShowElements, DocumentTitle = _lastTitle, Ids = ids });
            if (r != null) StatusText = r.Message;
        }

        // ── Inspect (K-54) ───────────────────────────────────────────────────

        public AsyncCommand InspectCommand { get; }
        public ItemCommand<InspectValueVm> SaveValueCommand { get; }

        private string _inspectTitle = "Nothing selected";
        public string InspectTitle { get => _inspectTitle; private set => Set(ref _inspectTitle, value); }

        private string _inspectClass = "";
        public string InspectClass { get => _inspectClass; private set => Set(ref _inspectClass, value); }

        private string _inspectNote = "Select one element in the model.";
        public string InspectNote { get => _inspectNote; private set => Set(ref _inspectNote, value); }

        private IReadOnlyList<InspectValueVm> _inspectValues = Array.Empty<InspectValueVm>();
        public IReadOnlyList<InspectValueVm> InspectValues { get => _inspectValues; private set => Set(ref _inspectValues, value); }

        private long _inspectId;

        private void OnSelectionChanged(object? sender, EventArgs e)
        {
            _log.Activity(_lastTitle, DateTime.Now);   // in memory only (decision 13)
            // Cheap: Inspect reads the model only when its tab is open, after the selection settles.
            if (SelectedTab != FillTab) return;
            _inspectTimer.Stop();
            _inspectTimer.Start();
        }

        private async Task InspectAsync()
        {
            try
            {
                InspectResult? r = await _host.InspectAsync();
                if (r == null) { InspectNote = "Open a model."; InspectValues = Array.Empty<InspectValueVm>(); return; }
                _inspectId = r.ElementId;
                if (r.Message != null)
                {
                    InspectTitle = r.SelectedCount == 0 ? "Nothing selected" : r.SelectedCount > 1 ? $"{r.SelectedCount} selected" : "Selected element";
                    InspectClass = "";
                    InspectNote = r.Message;
                    InspectValues = Array.Empty<InspectValueVm>();
                    return;
                }
                InspectTitle = r.Label;
                InspectClass = r.IfcClass.Length == 0 ? "No IFC class" : r.IfcClass + (r.Subtype.Length > 0 ? "." + r.Subtype : " (no CX subtype)");
                int missing = r.Values.Count(v => v.State != "filled");
                InspectNote = r.Values.Count > 0 ? $"{r.Category} · {missing} of {r.Values.Count} values missing" : r.ClassNote;
                InspectHelp = r.ClassNote + (r.Values.Count > 0 ? " Values marked \"type\" change every element of that type. Type N.A. for a text value left blank on purpose." : "");
                InspectValues = r.Values.Select(v => new InspectValueVm(v)).ToList();
            }
            catch (Exception ex)
            {
                InspectNote = "Inspect failed: " + ex.Message;
            }
        }

        private async Task SaveValueAsync(InspectValueVm v)
        {
            if (!v.CanEdit) return;
            string? err = await _host.SetValueAsync(_inspectId, v.Name, v.Value, v.Source.OnType);
            if (err != null) { v.Message = err; return; }
            _log.PanelWrites(_lastTitle, InspectClass.Length > 0 ? InspectClass : "Other", 1, DateTime.Now);
            await InspectAsync();
            IsStale = true;
            StaleText = "Values were edited in Inspect. Re-check to update the stages and the fill bar.";
        }

        // ── A-04: fill by type, as a table ───────────────────────────────────

        public AsyncCommand SaveTypesCommand { get; }
        public RelayCommand DiscardTypesCommand { get; }
        public ItemCommand<System.Collections.IList> FillSelectedCommand { get; }

        private IReadOnlyList<string> _groupOptions = Array.Empty<string>();
        /// <summary>IFC class.subtype groups, worst-filled first (from the completeness check).</summary>
        public IReadOnlyList<string> GroupOptions { get => _groupOptions; private set => Set(ref _groupOptions, value); }

        private string? _selectedGroup;
        public string? SelectedGroup
        {
            get => _selectedGroup;
            set { if (Set(ref _selectedGroup, value) && value != null) _ = LoadTypesAsync(); }
        }

        private TypeTable? _table;
        /// <summary>Cell → the value read from the model; null when the type has no such parameter.</summary>
        private readonly Dictionary<(long Type, string Param), string?> _original = new Dictionary<(long, string), string?>();

        private System.Data.DataView? _typeGrid;
        /// <summary>One row per type: hidden id, type, elements, then one column per type parameter (captions are the names).</summary>
        public System.Data.DataView? TypeGrid { get => _typeGrid; private set => Set(ref _typeGrid, value); }

        private IReadOnlyList<string> _columnOptions = Array.Empty<string>();
        public IReadOnlyList<string> ColumnOptions { get => _columnOptions; private set => Set(ref _columnOptions, value); }

        private string? _fillColumn;
        public string? FillColumn
        {
            get => _fillColumn;
            set
            {
                if (!Set(ref _fillColumn, value)) return;
                ValueOptions = _table?.Columns.FirstOrDefault(c => c.Name == value)?.Accepted ?? Array.Empty<string>();
            }
        }

        private IReadOnlyList<string> _valueOptions = Array.Empty<string>();
        public IReadOnlyList<string> ValueOptions { get => _valueOptions; private set => Set(ref _valueOptions, value); }

        private string _fillValue = "";
        public string FillValue { get => _fillValue; set => Set(ref _fillValue, value ?? ""); }

        private string _typesText = "";
        public string TypesText { get => _typesText; private set => Set(ref _typesText, value); }

        private int _pending;
        public int Pending { get => _pending; private set { if (Set(ref _pending, value)) { OnPropertyChanged(nameof(HasPending)); OnPropertyChanged(nameof(SaveTypesText)); } } }
        public bool HasPending => Pending > 0;
        public string SaveTypesText => Pending == 1 ? "Save 1 change" : $"Save {Pending} changes";

        private void PickWorstGroup()
        {
            if (SelectedGroup == null && GroupOptions.Count > 0) SelectedGroup = GroupOptions[0];
        }

        private static (string Entity, string Subtype)? GroupKey(string? g)
        {
            if (g == null) return null;
            string group = g.Split(' ')[0];
            int dot = group.IndexOf('.');
            return dot < 0 ? null : (group.Substring(0, dot), group.Substring(dot + 1));
        }

        private async Task LoadTypesAsync()
        {
            if (!(GroupKey(SelectedGroup) is { } key)) return;
            TypesText = "Reading…";
            try
            {
                TypeTable? t = await _host.GetTypeTableAsync(key.Entity, key.Subtype);
                _table = t;
                _original.Clear();
                if (t == null || t.Message != null)
                {
                    TypesText = t?.Message ?? "Open a model.";
                    TypeGrid = null;
                    ColumnOptions = Array.Empty<string>();
                    Pending = 0;
                    return;
                }
                var dt = new System.Data.DataTable();
                dt.Columns.Add("_id", typeof(long));
                dt.Columns.Add("Type", typeof(string));
                dt.Columns.Add("Count", typeof(string)).Caption = "Elements";
                for (int i = 0; i < t.Columns.Count; i++)
                {
                    var c = dt.Columns.Add("c" + i, typeof(string));
                    c.Caption = t.Columns[i].Name;
                    if (t.Columns[i].Accepted.Count > 0) c.ExtendedProperties["accepted"] = string.Join(" / ", t.Columns[i].Accepted.Take(12));
                }
                foreach (TypeRow r in t.Rows)
                {
                    var row = dt.NewRow();
                    row["_id"] = r.TypeId;
                    row["Type"] = r.Label;
                    row["Count"] = r.Instances.ToString("N0", CultureInfo.CurrentCulture);
                    for (int i = 0; i < t.Columns.Count; i++)
                    {
                        string? v = r.Values.TryGetValue(t.Columns[i].Name, out string? x) ? x : null;
                        _original[(r.TypeId, t.Columns[i].Name)] = v;
                        row["c" + i] = v ?? "n/a";
                    }
                    dt.Rows.Add(row);
                }
                dt.AcceptChanges();
                dt.ColumnChanged += (s, e) => Pending = CountEdits().Count;
                TypeGrid = dt.DefaultView;
                ColumnOptions = t.Columns.Select(c => c.Name).ToList();
                if (FillColumn == null || !ColumnOptions.Contains(FillColumn)) FillColumn = ColumnOptions.FirstOrDefault();
                Pending = 0;
                int empty = t.Rows.Sum(r => r.Values.Count(v => v.Value == ""));
                TypesText = $"{t.Rows.Count} types · {empty} empty type values"
                            + (t.InstanceParameters.Count > 0 ? $" · instance values ({string.Join(", ", t.InstanceParameters)}) are filled in Inspect" : "");
            }
            catch (Exception ex) { TypesText = "Couldn't read the types: " + ex.Message; }
        }

        private List<TypeEdit> CountEdits()
        {
            var edits = new List<TypeEdit>();
            if (TypeGrid == null || _table == null) return edits;
            foreach (System.Data.DataRowView rv in TypeGrid)
            {
                long id = (long)rv["_id"];
                for (int i = 0; i < _table.Columns.Count; i++)
                {
                    string name = _table.Columns[i].Name;
                    if (!_original.TryGetValue((id, name), out string? was) || was == null) continue; // the type has no such parameter
                    string now = (rv["c" + i] as string ?? "").Trim();
                    if (now != was) edits.Add(new TypeEdit(id, name, now));
                }
            }
            return edits;
        }

        /// <summary>Puts one value in the chosen column of the selected rows; saved with the other edits.</summary>
        private Task FillSelectedAsync(System.Collections.IList rows)
        {
            if (FillColumn == null || _table == null) return Task.CompletedTask;
            int i = _table.Columns.FindIndex(c => c.Name == FillColumn);
            if (i < 0) return Task.CompletedTask;
            int n = 0;
            foreach (object o in rows)
                if (o is System.Data.DataRowView rv && _original.TryGetValue(((long)rv["_id"], FillColumn), out string? was) && was != null)
                {
                    rv.Row["c" + i] = FillValue.Trim();
                    n++;
                }
            if (n == 0) TypesText = "Select rows in the table first.";
            return Task.CompletedTask;
        }

        private async Task SaveTypesAsync()
        {
            List<TypeEdit> edits = CountEdits();
            if (edits.Count == 0) return;
            int types = edits.Select(e => e.TypeId).Distinct().Count();
            var answer = MessageBox.Show($"Save {edits.Count} values on {types} types? Every element of those types changes.\n\nOne Undo takes it back.",
                "RSP CX Preflight", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
            try
            {
                FixResult? r = await _host.SetTypeValuesAsync(edits);
                if (r == null) return;
                string msg = r.Message;
                if (r.Changed) _log.PanelWrites(_lastTitle, SelectedGroup ?? "Types", edits.Count, DateTime.Now);
                await LoadTypesAsync();
                TypesText = msg;
                if (r.Changed)
                {
                    IsStale = true;
                    StaleText = "Type values changed. Re-check to update the fill bar.";
                }
            }
            catch (Exception ex) { TypesText = "Couldn't save: " + ex.Message; }
        }

        // ── Edition and disciplines of this file ────────────────────────────

        public AsyncCommand ApplyScopeCommand { get; }
        public AsyncCommand ResetScopeCommand { get; }
        public IReadOnlyList<string> EditionOptions { get; } = CopEditions.All.Select(CopEditions.Label).ToList();
        public IReadOnlyList<DisciplineVm> DisciplineOptions { get; }

        private string _selectedEdition = CopEditions.Label(CopEditions.Default);
        public string SelectedEdition { get => _selectedEdition; set => Set(ref _selectedEdition, value); }

        private string _headerEdition = "";
        /// <summary>The edition picker in the header: choosing one saves it for this file and re-checks.</summary>
        public string HeaderEdition
        {
            get => _headerEdition;
            set
            {
                if (value == null || value == _headerEdition) return;
                _headerEdition = value;
                OnPropertyChanged();
                SelectedEdition = value;
                if (_lastTitle.Length == 0) return;
                FileSettings old = FileSettingsStore.Get(_lastTitle);
                FileSettingsStore.Set(_lastTitle, new FileSettings
                {
                    Edition = CopEditions.All.First(e => CopEditions.Label(e) == value),
                    Disciplines = old.Disciplines,
                });
                _ = RunChecksAsync();
            }
        }

        private string _editionHint = "";
        public string EditionHint { get => _editionHint; private set => Set(ref _editionHint, value); }

        private bool _editionKnown = true;
        /// <summary>False when the edition is only the default: the header asks the user to choose.</summary>
        public bool EditionKnown { get => _editionKnown; private set => Set(ref _editionKnown, value); }

        private string _inspectHelp = "";
        public string InspectHelp { get => _inspectHelp; private set => Set(ref _inspectHelp, value); }

        private string _paramHelp = "";
        public string ParamHelp { get => _paramHelp; private set => Set(ref _paramHelp, value); }

        private string _scopeText = "";
        public string ScopeText { get => _scopeText; private set => Set(ref _scopeText, value); }

        private string _editionNote = "";
        public string EditionNote { get => _editionNote; private set => Set(ref _editionNote, value); }

        /// <summary>Saves the edition and disciplines for this file and checks it again with them.</summary>
        private async Task ApplyScopeAsync()
        {
            if (_lastTitle.Length == 0) { await RunChecksAsync(); return; }
            var picked = DisciplineOptions.Where(d => d.IsChecked).Select(d => d.Name).ToList();
            FileSettingsStore.Set(_lastTitle, new FileSettings
            {
                Edition = CopEditions.All.First(e => CopEditions.Label(e) == SelectedEdition),
                // None ticked means every discipline.
                Disciplines = picked,
            });
            await RunChecksAsync();
        }

        /// <summary>Forgets this file's settings: edition from the bound GUIDs, disciplines from the file name.</summary>
        private async Task ResetScopeAsync()
        {
            if (_lastTitle.Length > 0) FileSettingsStore.Set(_lastTitle, new FileSettings());
            await RunChecksAsync();
        }

        private void ShowScope(ModelSummary s)
        {
            _lastTitle = s.DocumentTitle;
            FileScope? sc = s.Scope;
            if (sc == null) return;
            SelectedEdition = CopEditions.Label(sc.Edition);
            foreach (DisciplineVm d in DisciplineOptions) d.IsChecked = sc.Disciplines.Contains(d.Name);
            ScopeText = $"{sc.DisciplinesText} ({sc.DisciplineSource})";
            EditionHint = sc.EditionKnown ? sc.EditionSource : "not known: choose it";
            EditionKnown = sc.EditionKnown;
            _headerEdition = CopEditions.Label(sc.Edition);
            OnPropertyChanged(nameof(HeaderEdition));
            ParameterAuditResult? a = s.ParameterAudit;
            var notes = new List<string>();
            if (sc.Evidence.Edition != null && sc.Evidence.Edition != sc.Edition)
                notes.Add($"The bound parameters look like {CopEditions.Label(sc.Evidence.Edition)} ({sc.Evidence.Describe()}).");
            if (a != null && a.WrongEditionGuid > 0)
                notes.Add($"{a.WrongEditionGuid} required parameters are bound from the {CopEditions.Label(CopEditions.Other(sc.Edition))} file (different GUID).");
            if (a != null && a.OtherEditionBound.Count > 0)
                notes.Add($"{a.OtherEditionBound.Count} bound parameters are {CopEditions.Label(CopEditions.Other(sc.Edition))} only and not needed here: "
                    + string.Join(", ", a.OtherEditionBound.Take(12).Select(p => p.Name)) + (a.OtherEditionBound.Count > 12 ? ", …" : "") + ".");
            EditionNote = string.Join("\n", notes);
        }

        private IReadOnlyList<LevelVm> _levels = Array.Empty<LevelVm>();
        public IReadOnlyList<LevelVm> Levels { get => _levels; private set => Set(ref _levels, value); }

        private string _storeysSummary = "Run the checks to read the levels.";
        public string StoreysSummary { get => _storeysSummary; private set => Set(ref _storeysSummary, value); }

        private string _statusText = "Not checked yet";
        public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }

        private bool _isRunning;
        public bool IsRunning { get => _isRunning; private set => Set(ref _isRunning, value); }

        private bool _isStale;
        public bool IsStale { get => _isStale; set => Set(ref _isStale, value); }

        private string _staleText = "";
        public string StaleText { get => _staleText; private set => Set(ref _staleText, value); }

        private int _changedSinceRun;
        private bool _levelsChangedSinceRun;
        private long _lastRunMs = long.MaxValue;

        private Task RunChecksAsync() => RunChecksAsync(auto: false);

        private async Task RunChecksAsync(bool auto)
        {
            if (IsRunning) return;
            ShowWelcome = false;   // any run (Get started, the ribbon, a fix) leaves the Get started screen
            _autoTimer.Stop();
            IsRunning = true;
            StatusText = auto ? "Re-checking the edits…" : "Checking…";
            try
            {
                ModelSummary? s = await _host.RunChecksAsync();
                if (s == null)
                {
                    StatusText = "Open a model to check it.";
                    return;
                }
                Show(s);
                AfterRun(s, auto);
                _lastRunMs = s.DurationMs;
                _changedSinceRun = 0;
                _levelsChangedSinceRun = false;
                IsStale = false;
                if (auto) StatusText = "Re-checked automatically after small edits · " + StatusText;
                if (SelectedTab == FillTab) await InspectAsync();
            }
            catch (Exception ex)
            {
                StatusText = "The check failed: " + ex.Message;
            }
            finally
            {
                IsRunning = false;
            }
        }

        private void Show(ModelSummary s)
        {
            DocumentTitle = s.DocumentTitle;
            ShowScope(s);
            Levels = s.Levels.OrderBy(l => l.ElevationMm).Select(l => new LevelVm(l)).ToList();
            int storeys = s.Levels.Count(l => l.IsBuildingStory);
            StoreysSummary = storeys == 0
                ? $"No level is set as Building Story ({s.Levels.Count} levels). The IFC would have no storeys."
                : $"{storeys} of {s.Levels.Count} levels are set as Building Story.";

            PreflightReport? r = s.Report;
            if (r != null)
            {
                StageReport st = r.Stages;
                Verdict = st.Verdict;
                Score = st.Percent + "%";
                ScoreTip = string.Join("\n", st.Score.Select(p => $"{p.Name}: {p.Earned:0.#} of {p.Weight:0}"));
                VerdictColour = st.IsReady ? "#2E6B45" : "#6B4A2E";
                Stage? current = st.Current;
                Headline = st.IsReady ? "Ready for IFC export" : current != null ? current.Name : "";
                Chips = st.Stages.Select((x, i) => new StageChipVm(i + 1, x, x == current)).ToList();
                Stages = st.Stages.Select((x, i) => new StageVm(i + 1, x, x == current)).ToList();
                Warnings = st.Warnings.Select(w => new StageItemVm(w)).ToList();
                StageItem? next = st.Next;
                Next = next == null ? null : Find(next.Id);
                NextTitle = next == null ? "" : next.Name;

                FillBar f = st.Fill;
                Segments = f.Total == 0
                    ? new[] { new SegmentVm("", 1, Colours.Track, "No values needed") }
                    : new[]
                    {
                        new SegmentVm("Filled", f.Filled, Colours.Pass, $"Filled · {f.Filled:N0} ({f.Share(f.Filled):P0})"),
                        new SegmentVm("Accepted blank", f.Accepted, Colours.Accepted, AcceptedTip(f, s.Project)),
                        new SegmentVm("Missing", f.Missing, Colours.Track, $"Missing · {f.Missing:N0} ({f.Share(f.Missing):P0})"),
                    }.Where(x => x.Weight > 0).ToList();
                FillText = f.Describe() + (f.Optional.Count > 0 ? $" · {f.Optional.Count} optional on this project, not counted" : "");
                Checks =r.Results.Select(c => new CheckVm(c)).ToList();
                _paramItem = st.Stages.SelectMany(x => x.Items).FirstOrDefault(i => i.Fix == FixKind.RepairParameters)
                             ?? st.Warnings.FirstOrDefault(i => i.Fix == FixKind.RepairParameters);

                CheckResult? comp = r.Result("completeness");
                GroupOptions = comp == null ? Array.Empty<string>()
                    : comp.Rows.Where(x => x.Cells.Count > 7).Select(x => $"{x.Cells[0]} · {x.Cells[7]} complete").ToList();
                if (SelectedGroup != null && !GroupOptions.Contains(SelectedGroup))
                {
                    string key = SelectedGroup.Split(new[] { " · " }, StringSplitOptions.None)[0];
                    SelectedGroup = GroupOptions.FirstOrDefault(g => g.StartsWith(key + " · ", StringComparison.Ordinal));
                }
            }
            else
            {
                Verdict = "NOT CHECKED";
                Score = "";
                ScoreTip = null;
                VerdictColour = "#353B45";
                Headline = s.RulesError ?? "The checks did not run";
                Chips = Array.Empty<StageChipVm>();
                Stages = Array.Empty<StageVm>();
                Warnings = Array.Empty<StageItemVm>();
                Next = null;
                FillText = "";
                Checks = Array.Empty<CheckVm>();
                _paramItem = null;
            }

            ParameterAuditResult? a = s.ParameterAudit;
            if (a != null)
            {
                ParamSummary = $"{a.Complete} of {a.Total} loaded · {a.Missing} missing · {a.Partial} missing categories";
                ParamHelp = (a.NoGatewayYet.Count > 0 ? $"Not required yet (no RSP_Gateway in the Excel): {string.Join(", ", a.NoGatewayYet)}. " : "")
                    + (a.UnknownExcelCategories.Count > 0 ? "Excel categories that aren't Revit categories: " + string.Join(", ", a.UnknownExcelCategories) + "." : "");
                ParamRows = a.Rows.Select(row => new ParamRowVm(row)).ToList();
                _plan = a.Injection;
            }
            else
            {
                _plan = null;
                ParamSummary = s.RulesError ?? "The parameter audit did not run.";
                ParamRows = Array.Empty<ParamRowVm>();
            }
            RulesText = s.RulesVersion ?? "";
            CanAddParameters = _plan != null && !_plan.IsEmpty && _paramItem != null;
            AddParametersText = CanAddParameters ? $"Add missing parameters ({_plan!.Count})" : "";
            AddParametersDetail = _plan == null ? "" : _plan.Describe();
            InjectionText = "";
            StatusText = string.Format(CultureInfo.InvariantCulture,
                "Checked {0:HH:mm} · {1:N0} elements · {2:N1} s", s.CheckedAt, s.IndexedElements > 0 ? s.IndexedElements : s.ElementCount, s.DurationMs / 1000.0)
                + (s.RulesError != null ? " · " + s.RulesError : "")
                + (s.ParityFile != null ? " · parity file written: " + s.ParityFile : "");
        }

        /// <summary>
        /// Decision 5: small edits are re-checked by themselves when the last full run was quick
        /// (under 1 s); large change sets and level edits ask instead. Nothing here reads the model.
        /// </summary>
        private void OnModelChanged(object? sender, ModelChangedEventArgs e)
        {
            if (e.ByCategory.Count > 0) _log.RevitEdits(e.DocumentTitle.Length > 0 ? e.DocumentTitle : _lastTitle, e.ByCategory, DateTime.Now);
            _changedSinceRun += e.ChangedElements;
            _levelsChangedSinceRun |= e.LevelsChanged;
            if (IsRunning) return;
            if (!_levelsChangedSinceRun && _changedSinceRun <= AutoRecheckMaxChanges && _lastRunMs <= AutoRecheckMs)
            {
                _autoTimer.Stop();
                _autoTimer.Start(); // waits for the edits to settle
                return;
            }
            StaleText = string.Format(CultureInfo.InvariantCulture,
                "{0:N0} elements edited since the last check{1}. Results may be out of date.",
                _changedSinceRun, _levelsChangedSinceRun ? ", including levels" : "");
            IsStale = true;
        }
    }
}
