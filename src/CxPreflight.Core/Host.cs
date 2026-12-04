using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CxPreflight.Core
{
    /// <summary>A Revit level as the checks see it.</summary>
    public sealed class LevelInfo
    {
        public LevelInfo(string name, double elevationMm, bool isBuildingStory)
        {
            Name = name;
            ElevationMm = elevationMm;
            IsBuildingStory = isBuildingStory;
        }

        public string Name { get; }
        public double ElevationMm { get; }
        public bool IsBuildingStory { get; }
    }

    /// <summary>What one check run read from the model.</summary>
    public sealed class ModelSummary
    {
        public string DocumentTitle { get; set; } = "";
        public int ElementCount { get; set; }
        public IReadOnlyList<LevelInfo> Levels { get; set; } = Array.Empty<LevelInfo>();
        public DateTime CheckedAt { get; set; }
        public long DurationMs { get; set; }

        /// <summary>Every check, the readiness score and the next step; null when the rules could not be loaded.</summary>
        public Checks.PreflightReport? Report { get; set; }
        /// <summary>The CX parameter audit; null when the rules could not be loaded (see <see cref="RulesError"/>).</summary>
        public Rules.ParameterAuditResult? ParameterAudit => Report?.Audit;
        /// <summary>The COP edition and disciplines the run used, and where each came from.</summary>
        public Rules.FileScope? Scope { get; set; }
        /// <summary>Seconds spent reading the model and running the checks, for the status line.</summary>
        public double ChecksSeconds { get; set; }
        /// <summary>Elements the audit indexed (those in categories the checklist can use).</summary>
        public int IndexedElements { get; set; }
        public string? RulesError { get; set; }
        /// <summary>e.g. "IFC-SG mapping 2025-12-01 · checklist 0.1.0-draft (COP 3.1, …)".</summary>
        public string? RulesVersion { get; set; }
        /// <summary>Where a parity dump was written (Shift + Run Checks), else null.</summary>
        public string? ParityFile { get; set; }
    }

    /// <summary>Edits made in Revit since the last run, counted cheaply as they happen.</summary>
    public sealed class ModelChangedEventArgs : EventArgs
    {
        public ModelChangedEventArgs(int changedElements, bool levelsChanged)
        {
            ChangedElements = changedElements;
            LevelsChanged = levelsChanged;
        }

        public int ChangedElements { get; }
        public bool LevelsChanged { get; }
    }

    /// <summary>
    /// What the sidebar asks of its host. Inside Revit the host queues the work
    /// onto Revit's API thread; in the preview app it returns sample data.
    /// The sidebar never touches the Revit API itself.
    /// </summary>
    public interface IPreflightHost
    {
        /// <summary>Runs the checks on the active model; null when no model is open.</summary>
        Task<ModelSummary?> RunChecksAsync(CancellationToken cancellationToken = default);

        /// <summary>Loads and binds the parameters in the plan (one undoable transaction); null when no model is open.</summary>
        Task<Rules.InjectionResult?> AddParametersAsync(Rules.InjectionPlan plan, CancellationToken cancellationToken = default);

        /// <summary>Applies a fix in one undoable transaction, or runs a guided action (K-51); null when no model is open.</summary>
        Task<FixResult?> ApplyFixAsync(FixRequest request, CancellationToken cancellationToken = default);

        /// <summary>The selected element's IFC class and CX values; reads the current selection.</summary>
        Task<InspectResult?> InspectAsync(CancellationToken cancellationToken = default);

        /// <summary>Writes one value on an element (or on its type when <paramref name="onType"/>); returns an error, or null.</summary>
        Task<string?> SetValueAsync(long elementId, string parameter, string value, bool onType, CancellationToken cancellationToken = default);

        /// <summary>A-04: the family types exported as one IFC class and subtype, with their CX type values.</summary>
        Task<TypeTable?> GetTypeTableAsync(string entity, string subtype, CancellationToken cancellationToken = default);

        /// <summary>A-04: type values edited in the table, written in one undoable transaction.</summary>
        Task<FixResult?> SetTypeValuesAsync(IReadOnlyList<TypeEdit> edits, CancellationToken cancellationToken = default);

        /// <summary>Raised on the UI thread after edits made outside the panel.</summary>
        event EventHandler<ModelChangedEventArgs>? ModelChanged;

        /// <summary>Raised on the UI thread when Revit's selection changes (cheap: no model reading).</summary>
        event EventHandler? SelectionChanged;
    }
}
