using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CxPreflight.Core;
using CxPreflight.Core.Project;
using CxPreflight.Core.Rules;

namespace CxPreflight.UI
{
    /// <summary>One file in the setup form (K-40, K-41).</summary>
    public sealed class SetupFileVm : ObservableObject
    {
        public SetupFileVm(ProjectFile f) => File = f;

        public ProjectFile File { get; }
        public string Name => File.Name + (File.Kind == "ifc" ? "  (IFC)" : "");
        public string Discipline { get => File.Discipline; set { File.Discipline = value.Trim().ToUpperInvariant(); OnPropertyChanged(); } }
        public string Block { get => File.Block; set { File.Block = value.Trim(); OnPropertyChanged(); } }
        public IReadOnlyList<string> RoleOptions { get; } = FileRoles.All.Select(FileRoles.Label).ToList();
        public string Role
        {
            get => FileRoles.Label(File.Role);
            set
            {
                string r = FileRoles.All.FirstOrDefault(x => FileRoles.Label(x) == value) ?? FileRoles.Reference;
                if (r == File.Role) return;
                File.Role = r;
                File.ConfirmedBy = "";   // a changed role needs confirming again
                OnPropertyChanged();
                OnPropertyChanged(nameof(Confirmed));
            }
        }
        /// <summary>K-41: the discipline lead confirms the role.</summary>
        public bool Confirmed
        {
            get => File.ConfirmedBy.Length > 0;
            set { File.ConfirmedBy = value ? Environment.UserName : ""; OnPropertyChanged(); OnPropertyChanged(nameof(ConfirmedText)); }
        }
        public string ConfirmedText => File.ConfirmedBy.Length > 0 ? "by " + File.ConfirmedBy : "";
        public string Weight
        {
            get => File.Weight?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            set => File.Weight = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) && w >= 0 ? w : (double?)null;
        }
        public bool Active { get => File.Active; set { File.Active = value; OnPropertyChanged(); } }
        public string Evidence => File.Evidence.Count > 0 ? "Role set from: " + string.Join(", ", File.Evidence) : "";
    }

    public sealed class OptionalVm
    {
        public OptionalVm(OptionalParam o) => Item = o;
        public OptionalParam Item { get; }
        public string Text => Item.Parameter;
        public string Sub => $"{Item.Reason} · {Item.By}, {Item.At}";
    }

    public sealed class RuleVm
    {
        public RuleVm(BlankRule r, int accepted)
        {
            Rule = r;
            Text = r.Describe();
            Sub = (r.Reason.Length > 0 ? r.Reason + " · " : "") + $"{accepted:N0} blanks accepted in this model · {r.By}, {r.At}";
        }
        public BlankRule Rule { get; }
        public string Text { get; }
        public string Sub { get; }
    }

    /// <summary>
    /// Project Setup (decisions 7–9, K-01, K-03, K-04, K-40, K-41, A-05, A-06, K-46, K-47, K-49).
    /// The Project Architect fills the form; the BIM Lead checks it and owns files, roles, people,
    /// optional parameters and blank rules. Saved to project.json in the .cxproject folder.
    /// </summary>
    public sealed class ProjectSetupViewModel : ObservableObject
    {
        private readonly IPreflightHost _host;
        private readonly ProjectLog _log;
        private readonly string _modelTitle;
        private readonly IReadOnlyCollection<string> _mandatory;
        private readonly IReadOnlyDictionary<string, int> _byRule;
        private CxProject _project;
        private readonly List<string> _changes = new List<string>();

        public ProjectSetupViewModel(IPreflightHost host, string? root, CxProject? project, string modelTitle,
            IReadOnlyList<string> parameterNames, IReadOnlyList<string> classNames, IReadOnlyCollection<string> mandatory,
            IReadOnlyDictionary<string, int> byRule, ProjectLog log)
        {
            _host = host;
            _log = log;
            _modelTitle = modelTitle;
            _mandatory = mandatory;
            _byRule = byRule;
            Root = root;
            _project = project ?? CxProject.New("", "");
            ParameterNames = parameterNames;
            ClassNames = classNames;
            Load();
            CreateFolderCommand = new RelayCommand(CreateFolder);
            OpenFolderCommand = new RelayCommand(OpenFolder);
            ScanCommand = new AsyncCommand(ScanAsync);
            AddIfcCommand = new RelayCommand(AddIfc);
            AddOptionalCommand = new RelayCommand(AddOptional);
            RemoveOptionalCommand = new ItemCommand<OptionalVm>(o => { _project.Optional.Remove(o.Item); _changes.Add("optional removed: " + o.Item.Parameter); Refresh(); return Task.CompletedTask; });
            AddRuleCommand = new RelayCommand(AddRule);
            RemoveRuleCommand = new ItemCommand<RuleVm>(r => { _project.BlankRules.Remove(r.Rule); _changes.Add("blank rule removed: " + r.Rule.Describe()); Refresh(); return Task.CompletedTask; });
            MarkCheckedCommand = new RelayCommand(() => { _project.CheckedBy = User; _project.CheckedAt = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); OnPropertyChanged(nameof(CheckedText)); _changes.Add("form checked"); });
        }

        public string User { get; } = Environment.UserName;
        public string? Root { get; private set; }
        public IReadOnlyList<string> ParameterNames { get; }
        public IReadOnlyList<string> ClassNames { get; }

        public RelayCommand CreateFolderCommand { get; }
        public RelayCommand OpenFolderCommand { get; }
        public AsyncCommand ScanCommand { get; }
        public RelayCommand AddIfcCommand { get; }
        public RelayCommand AddOptionalCommand { get; }
        public ItemCommand<OptionalVm> RemoveOptionalCommand { get; }
        public RelayCommand AddRuleCommand { get; }
        public ItemCommand<RuleVm> RemoveRuleCommand { get; }
        public RelayCommand MarkCheckedCommand { get; }

        public string FolderText => Root ?? "No project folder yet: create one in the project's SharePoint / Teams folder (synced by OneDrive), or open one.";
        public bool HasFolder => Root != null;

        // ── Rights (K-01, decision 9) ───────────────────────────────────────

        public bool CanEditForm => _project.CanEditForm(User);
        public bool CanEditSetup => _project.CanEditSetup(User);
        public string RightsText => _project.BimLeads.Count == 0
            ? "No BIM Lead yet: add yourself under People to own this project."
            : CanEditSetup ? "You are a BIM Lead on this project."
            : CanEditForm ? "Project Architect: you can fill in the form; the BIM Lead checks it and sets up files and rules."
            : "Read only: only the project's BIM Leads and Project Architects can edit.";

        // ── The form ────────────────────────────────────────────────────────

        private string _code = "", _name = "", _developer = "", _gateway = "Design", _edition = "", _typologies = "", _leads = "", _architects = "";
        public string Code { get => _code; set => Set(ref _code, value); }
        public string Name { get => _name; set => Set(ref _name, value); }
        public string Developer { get => _developer; set => Set(ref _developer, value); }
        public IReadOnlyList<string> GatewayOptions { get; } = new[] { "Design", "Construction" };
        public string Gateway { get => _gateway; set => Set(ref _gateway, value); }
        public IReadOnlyList<string> EditionOptions { get; } = CopEditions.All.Select(CopEditions.Label).ToList();
        /// <summary>K-04: one COP edition for the whole project.</summary>
        public string Edition { get => _edition; set => Set(ref _edition, value); }
        /// <summary>K-03: one line per block, "BLK6: Residential".</summary>
        public string Typologies { get => _typologies; set => Set(ref _typologies, value); }
        public string BimLeads { get => _leads; set => Set(ref _leads, value); }
        public string ProjectArchitects { get => _architects; set => Set(ref _architects, value); }
        public string CheckedText => _project.CheckedBy.Length > 0 ? $"Checked by {_project.CheckedBy}, {_project.CheckedAt}" : "Not checked by a BIM Lead yet";

        public ObservableCollection<SetupFileVm> Files { get; } = new ObservableCollection<SetupFileVm>();
        public ObservableCollection<OptionalVm> Optional { get; } = new ObservableCollection<OptionalVm>();
        public ObservableCollection<RuleVm> Rules { get; } = new ObservableCollection<RuleVm>();

        private string _message = "";
        public string Message { get => _message; set => Set(ref _message, value); }

        // ── Optional parameters (K-46, K-47) ────────────────────────────────

        private string? _newOptional;
        public string? NewOptional { get => _newOptional; set => Set(ref _newOptional, value); }
        private string _newOptionalReason = "";
        public string NewOptionalReason { get => _newOptionalReason; set => Set(ref _newOptionalReason, value); }

        private void AddOptional()
        {
            string p = (NewOptional ?? "").Trim();
            if (p.Length == 0) { Message = "Choose the parameter."; return; }
            if (NewOptionalReason.Trim().Length == 0) { Message = "Give the reason (K-47: optional needs a reason)."; return; }
            if (_mandatory.Contains(p)) { Message = $"{p} is mandatory: it can't be optional."; return; }
            if (_project.Optional.Any(o => o.Parameter == p)) { Message = $"{p} is already optional."; return; }
            _project.Optional.Add(new OptionalParam { Parameter = p, Reason = NewOptionalReason.Trim(), By = User, At = Today });
            _changes.Add("optional added: " + p + " (" + NewOptionalReason.Trim() + ")");
            NewOptional = null;
            NewOptionalReason = "";
            Message = "";
            Refresh();
        }

        // ── Blank rules (K-49) ──────────────────────────────────────────────

        public IReadOnlyList<string> SourceOptions { get; } = new[] { "CX value", "Revit parameter", "IFC class", "Subtype", "Family type" };
        public IReadOnlyList<string> OpOptions { get; } = BlankRule.Ops;
        private string? _ruleParam, _ruleClass;
        private string _ruleSubtype = "", _ruleSource = "CX value", _ruleName = "", _ruleOp = "is", _ruleValue = "", _ruleReason = "";
        public string? RuleParameter { get => _ruleParam; set => Set(ref _ruleParam, value); }
        public string? RuleClass { get => _ruleClass; set => Set(ref _ruleClass, value); }
        public string RuleSubtype { get => _ruleSubtype; set => Set(ref _ruleSubtype, value); }
        public string RuleSource { get => _ruleSource; set { if (Set(ref _ruleSource, value)) OnPropertyChanged(nameof(RuleNeedsName)); } }
        public bool RuleNeedsName => RuleSource == "CX value" || RuleSource == "Revit parameter";
        public string RuleName { get => _ruleName; set => Set(ref _ruleName, value); }
        public string RuleOp { get => _ruleOp; set => Set(ref _ruleOp, value); }
        public string RuleValue { get => _ruleValue; set => Set(ref _ruleValue, value); }
        public string RuleReason { get => _ruleReason; set => Set(ref _ruleReason, value); }

        private void AddRule()
        {
            var r = new BlankRule
            {
                Id = _project.NextRuleId(),
                Parameter = (RuleParameter ?? "").Trim(),
                Entity = (RuleClass ?? "").Trim(),
                Subtype = RuleSubtype.Trim().ToUpperInvariant(),
                WhenSource = RuleSource switch { "Revit parameter" => "revit", "IFC class" => "class", "Subtype" => "subtype", "Family type" => "type", _ => "cx" },
                WhenName = RuleNeedsName ? RuleName.Trim() : "",
                WhenOp = RuleOp,
                WhenValue = RuleValue.Trim(),
                Reason = RuleReason.Trim(),
                By = User,
                At = Today,
            };
            string? problem = BlankRules.Problem(r, _mandatory.ToList());
            if (problem != null) { Message = problem; return; }
            _project.BlankRules.Add(r);
            _changes.Add("blank rule added: " + r.Describe());
            RuleValue = "";
            RuleReason = "";
            Message = "Rule added. Its count shows after the next check.";
            Refresh();
        }

        // ── Folder ──────────────────────────────────────────────────────────

        private void CreateFolder()
        {
            if (Code.Trim().Length == 0) { Message = "Type the project number first: the folder is named after it."; return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Where should the project folder go? (the project's SharePoint / Teams folder)",
                FileName = Code.Trim() + ProjectStore.Extension,
                Filter = "CX project folder|*" + ProjectStore.Extension,
                OverwritePrompt = false,
            };
            if (dlg.ShowDialog() != true) return;
            string parent = Path.GetDirectoryName(dlg.FileName) ?? "";
            string target = Path.Combine(parent, Code.Trim() + ProjectStore.Extension);
            if (ProjectStore.IsProjectFolder(target)) { Message = "That folder already holds a project: use Open."; return; }
            try
            {
                Root = ProjectStore.Create(parent, Code.Trim());
                if (_project.BimLeads.Count == 0 && BimLeads.Trim().Length == 0) BimLeads = User;   // decision 9: whoever creates it starts as BIM Lead
                OnPropertyChanged(nameof(FolderText));
                OnPropertyChanged(nameof(HasFolder));
                Message = "Folder created. Add the files, then Save.";
            }
            catch (Exception ex) { Message = "Couldn't create the folder: " + ex.Message; }
        }

        private void OpenFolder()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open a CX project: pick project.json inside the .cxproject folder",
                Filter = "CX project|project.json",
            };
            if (dlg.ShowDialog() != true) return;
            string? root = Path.GetDirectoryName(dlg.FileName);
            try
            {
                _project = ProjectStore.Load(root!);
                Root = root;
                Load();
                Message = "Opened. Save links this model to the project on this PC.";
            }
            catch (Exception ex) { Message = "Not a CX project: " + ex.Message; }
        }

        // ── Files (A-06, K-40) ──────────────────────────────────────────────

        private async Task ScanAsync()
        {
            IReadOnlyList<FileEvidence>? found;
            try { found = await _host.ScanProjectFilesAsync(); }
            catch (Exception ex) { Message = "Couldn't read the model: " + ex.Message; return; }
            if (found == null) { Message = "Open a model first."; return; }
            int added = 0, updated = 0;
            foreach (FileEvidence e in found)
            {
                ProjectFile? have = _project.Files.FirstOrDefault(f => string.Equals(FileSettingsStore.ModelKey(f.Name), FileSettingsStore.ModelKey(e.Name), StringComparison.OrdinalIgnoreCase));
                if (have != null)
                {
                    if (have.Path.Length == 0 && e.Path.Length > 0) { have.Path = e.Path; updated++; }
                    continue;
                }
                _project.Files.Add(FileSetup.NewFile(_project, e));
                added++;
            }
            _changes.Add($"files scanned: {added} added");
            Message = added == 0 ? "No new files: this model and its links are listed." : $"Added {added} files. Check each role, then tick Confirmed.";
            RefreshFiles();
        }

        private void AddIfc()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Consultant IFC files", Filter = "IFC|*.ifc", Multiselect = true };
            if (dlg.ShowDialog() != true) return;
            foreach (string path in dlg.FileNames)
            {
                string name = Path.GetFileName(path);
                if (_project.Files.Any(f => f.Kind == "ifc" && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))) continue;
                var f = new ProjectFile { Id = _project.NextFileId(), Name = name, Kind = "ifc", Path = path, Discipline = FileSetup.DisciplineCode(name), Block = FileSetup.Block(name), Role = FileRoles.Exported };
                f.Evidence.Add("consultant IFC");
                _project.Files.Add(f);
            }
            RefreshFiles();
        }

        // ── Load and save ───────────────────────────────────────────────────

        private void Load()
        {
            Code = _project.Code;
            Name = _project.Name;
            Developer = _project.Developer;
            Gateway = _project.Gateway == "construction" ? "Construction" : "Design";
            Edition = _project.Edition.Length > 0 ? CopEditions.Label(_project.Edition) : "";
            Typologies = string.Join(Environment.NewLine, _project.Typologies.Select(t => t.Block + ": " + t.Typology));
            BimLeads = string.Join(Environment.NewLine, _project.BimLeads);
            ProjectArchitects = string.Join(Environment.NewLine, _project.ProjectArchitects);
            OnPropertyChanged(nameof(FolderText));
            OnPropertyChanged(nameof(HasFolder));
            OnPropertyChanged(nameof(CheckedText));
            Refresh();
        }

        private void Refresh()
        {
            RefreshFiles();
            Optional.Clear();
            foreach (OptionalParam o in _project.Optional) Optional.Add(new OptionalVm(o));
            Rules.Clear();
            foreach (BlankRule r in _project.BlankRules) Rules.Add(new RuleVm(r, _byRule.TryGetValue(r.Id, out int n) ? n : 0));
            OnPropertyChanged(nameof(CanEditForm));
            OnPropertyChanged(nameof(CanEditSetup));
            OnPropertyChanged(nameof(RightsText));
        }

        private void RefreshFiles()
        {
            Files.Clear();
            foreach (ProjectFile f in _project.Files.OrderBy(f => f.Discipline, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal))
                Files.Add(new SetupFileVm(f));
        }

        /// <summary>Validates, writes project.json and links this model to the folder. True when saved.</summary>
        public bool Save()
        {
            if (Root == null) { Message = "Create or open the project folder first."; return false; }
            if (!CanEditForm) { Message = "Only the project's BIM Leads and Project Architects can save changes."; return false; }
            if (Code.Trim().Length == 0) { Message = "Type the project number."; return false; }
            string edition = CopEditions.All.FirstOrDefault(e => CopEditions.Label(e) == Edition) ?? "";
            if (edition.Length == 0) { Message = "Choose the COP edition (one for the whole project)."; return false; }

            bool formChanged = _project.Code != Code.Trim() || _project.Name != Name.Trim() || _project.Developer != Developer.Trim()
                               || _project.Edition != edition || (_project.Gateway == "construction") != (Gateway == "Construction");
            _project.Code = Code.Trim();
            _project.Name = Name.Trim();
            _project.Developer = Developer.Trim();
            _project.Gateway = Gateway == "Construction" ? "construction" : "design";
            _project.Edition = edition;
            _project.Typologies.Clear();
            foreach (string line in Lines(Typologies))
            {
                int c = line.IndexOf(':');
                _project.Typologies.Add(c > 0 ? new BlockTypology { Block = line.Substring(0, c).Trim(), Typology = line.Substring(c + 1).Trim() } : new BlockTypology { Block = "", Typology = line });
            }
            if (CanEditSetup)
            {
                _project.BimLeads.Clear();
                _project.BimLeads.AddRange(Lines(BimLeads));
                _project.ProjectArchitects.Clear();
                _project.ProjectArchitects.AddRange(Lines(ProjectArchitects));
            }
            // K-01: a form changed by someone other than a BIM Lead needs checking again.
            if (formChanged && !_project.IsBimLead(User)) { _project.CheckedBy = ""; _project.CheckedAt = ""; }
            if (formChanged) _changes.Add("form saved");
            _project.History.Add(new HistoryEntry { At = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), By = User, What = _changes.Count > 0 ? string.Join("; ", _changes) : "saved" });
            try
            {
                ProjectStore.Save(Root, _project, DateTime.Now);
                if (_modelTitle.Length > 0) ProjectLinks.Set(_modelTitle, Root);
                foreach (string c in _changes) _log.Setup(_modelTitle, c, DateTime.Now);
                _changes.Clear();
                return true;
            }
            catch (Exception ex) { Message = "Couldn't save: " + ex.Message; return false; }
        }

        private static IEnumerable<string> Lines(string text) =>
            (text ?? "").Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

        private static string Today => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
