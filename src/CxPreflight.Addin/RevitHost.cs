using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using CxPreflight.Core;
using CxPreflight.Core.Rules;

namespace CxPreflight.Addin
{
    /// <summary>
    /// IPreflightHost inside Revit: queues checks onto the API thread and
    /// reports edits made outside the panel.
    /// </summary>
    internal sealed class RevitHost : IPreflightHost
    {
        private readonly RevitQueue _queue;

        public RevitHost(RevitQueue queue) => _queue = queue;

        public event EventHandler<ModelChangedEventArgs>? ModelChanged;

        /// <summary>Set by Shift + Run Checks: the next run also writes a parity dump.</summary>
        public bool WriteParityNext { get; set; }

        /// <summary>The rules files shipped with the add-in, used when pyRevit's copies are not there.</summary>
        private static string BundledRulesDir =>
            Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "", "Rules");

        public async Task<ModelSummary?> RunChecksAsync(CancellationToken cancellationToken = default)
        {
            bool parity = WriteParityNext;
            WriteParityNext = false;

            // File reading stays off Revit's API thread; only the model reading is queued.
            IReadOnlyDictionary<string, Ruleset>? editions = null;
            string? rulesError = null;
            try
            {
                editions = await Task.Run(() => RulesetLocator.LoadEditions(BundledRulesDir), cancellationToken);
                if (editions.Count == 0) rulesError = "No COP rules found in " + BundledRulesDir;
            }
            catch (Exception ex) { rulesError = "Could not load the IFC-SG rules: " + ex.Message; }

            VersionRules versions = await Task.Run(() => VersionRules.Load(BundledRulesDir), cancellationToken);

            ModelSummary? s = await _queue.Run<ModelSummary?>(app =>
            {
                ModelReader.Versions = versions;
                Document? doc = app.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument) return null;
                if (editions == null || editions.Count == 0) return ModelReader.Read(doc, null, false);
                if (parity) ModelReader.Read(doc, RulesetLocator.LoadCached(BundledRulesDir), true); // pyRevit-compatible dump, for the parity tests
                return ModelReader.ReadForFile(doc, editions, false);
            });
            if (s != null && rulesError != null) s.RulesError = rulesError;
            if (s != null) s.MandatoryParameters = await Task.Run(() => Core.Project.MandatoryParameters.Load(BundledRulesDir), cancellationToken);
            return s;
        }

        public Task<InjectionResult?> AddParametersAsync(InjectionPlan plan, CancellationToken cancellationToken = default) =>
            _queue.Run<InjectionResult?>(app =>
            {
                Document? doc = app.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument) return null;
                if (plan.DocumentTitle.Length > 0 && doc.Title != plan.DocumentTitle)
                    return new InjectionResult { Error = $"the active model is {doc.Title}, not {plan.DocumentTitle}. Run the checks again." };
                return ParameterInjector.Apply(app.Application, doc, plan);
            });

        public Task<FixResult?> ApplyFixAsync(FixRequest request, CancellationToken cancellationToken = default) =>
            _queue.Run<FixResult?>(app =>
            {
                Document? doc = app.ActiveUIDocument?.Document;
                if (doc == null || doc.IsFamilyDocument) return null;
                if (request.DocumentTitle.Length > 0 && doc.Title != request.DocumentTitle)
                    return FixResult.Info($"The active model is {doc.Title}, not {request.DocumentTitle}. Run the checks again.");
                return Fixes.Apply(app, doc, request);
            });

        public Task<InspectResult?> InspectAsync(CancellationToken cancellationToken = default) =>
            _queue.Run<InspectResult?>(app => app.ActiveUIDocument?.Document is Document d && !d.IsFamilyDocument ? Inspector.Inspect(app) : null);

        public Task<string?> SetValueAsync(long elementId, string parameter, string value, bool onType, CancellationToken cancellationToken = default) =>
            _queue.Run<string?>(app =>
            {
                Document? doc = app.ActiveUIDocument?.Document;
                return doc == null ? "Open a model." : Inspector.SetValue(doc, elementId, parameter, value, onType);
            });

        public Task<TypeTable?> GetTypeTableAsync(string entity, string subtype, CancellationToken cancellationToken = default) =>
            _queue.Run<TypeTable?>(app => app.ActiveUIDocument?.Document is Document d && !d.IsFamilyDocument ? Inspector.Types(d, entity, subtype) : null);

        public Task<FixResult?> SetTypeValuesAsync(IReadOnlyList<TypeEdit> edits, CancellationToken cancellationToken = default) =>
            _queue.Run<FixResult?>(app => app.ActiveUIDocument?.Document is Document d && !d.IsFamilyDocument ? Inspector.SetTypes(d, edits) : null);

        public Task<IReadOnlyList<Core.Project.FileEvidence>?> ScanProjectFilesAsync(CancellationToken cancellationToken = default) =>
            _queue.Run<IReadOnlyList<Core.Project.FileEvidence>?>(app =>
                app.ActiveUIDocument?.Document is Document d && !d.IsFamilyDocument ? ProjectContext.Scan(d) : null);

        public event EventHandler? SelectionChanged;

        /// <summary>Revit's SelectionChanged: only raises the event; Inspect reads the model later, through the queue.</summary>
        public void OnSelectionChanged(object? sender, Autodesk.Revit.UI.Events.SelectionChangedEventArgs e) =>
            SelectionChanged?.Invoke(this, EventArgs.Empty);

        /// <summary>
        /// Called from Revit's DocumentChanged event. Kept cheap on purpose:
        /// counts ids and checks for level edits, no file or network work
        /// (decision 13: logging and tracking must never slow Revit down).
        /// </summary>
        public void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            Document doc = e.GetDocument();
            if (doc.IsFamilyDocument) return;

            int changed = e.GetAddedElementIds().Count + e.GetModifiedElementIds().Count + e.GetDeletedElementIds().Count;
            if (changed == 0) return;

            var levelFilter = new ElementClassFilter(typeof(Level));
            bool levels = e.GetAddedElementIds(levelFilter).Count > 0 || e.GetModifiedElementIds(levelFilter).Count > 0;

            // For the project log (K-68): edited elements by category, from memory only, capped.
            var byCategory = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ElementId id in e.GetAddedElementIds().Concat(e.GetModifiedElementIds()).Take(200))
            {
                string cat = doc.GetElement(id)?.Category?.Name ?? "";
                if (cat.Length > 0) byCategory[cat] = byCategory.TryGetValue(cat, out int n) ? n + 1 : 1;
            }

            // DocumentChanged runs on Revit's main thread, which is also the pane's UI thread.
            ModelChanged?.Invoke(this, new ModelChangedEventArgs(changed, levels, byCategory, doc.Title));
        }
    }
}
