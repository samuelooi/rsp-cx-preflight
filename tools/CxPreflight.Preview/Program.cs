using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CxPreflight.Core;
using CxPreflight.UI;

namespace CxPreflight.Preview
{
    /// <summary>
    /// The sidebar in a 400 px window, fed by sample data shaped like ABCD BLK3.
    /// "Simulate an edit" raises the same event Revit's DocumentChanged would.
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            var host = new SampleHost();
            var panel = new PreflightPanel(host);

            var simulate = new Button { Content = "Simulate an edit in Revit", Margin = new Thickness(8), Padding = new Thickness(8, 4, 8, 4) };
            simulate.Click += (_, _) => host.SimulateEdit();

            var root = new DockPanel();
            DockPanel.SetDock(simulate, Dock.Bottom);
            root.Children.Add(simulate);
            root.Children.Add(panel);

            var window = new Window
            {
                Title = "RSP CX Preflight Â· preview (no Revit)",
                Width = 420,
                Height = 860,
                Content = root,
            };
            new Application().Run(window);
        }
    }

    internal sealed class SampleHost : IPreflightHost
    {
        public event EventHandler<ModelChangedEventArgs>? ModelChanged;

        public async Task<Core.Rules.InjectionResult?> AddParametersAsync(Core.Rules.InjectionPlan plan, CancellationToken cancellationToken = default)
        {
            await Task.Delay(300, cancellationToken);
            var r = new Core.Rules.InjectionResult { CategoriesBound = plan.Items.Sum(i => i.Categories.Count) };
            foreach (var i in plan.Items) (i.Extend ? r.Extended : r.Loaded).Add(i.Name);
            return r;
        }

        public async Task<ModelSummary?> RunChecksAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(800, cancellationToken); // feel of a real run
            var levels = new List<LevelInfo>
            {
                new LevelInfo("Level 01", 0, false),
                new LevelInfo("Level 02", 4500, false),
                new LevelInfo("Level 03", 10450, false),
                new LevelInfo("Roof", 14200, false),
                new LevelInfo("T.O. Parapet", 15300, false),
                new LevelInfo("Ref - FFL", 150, false),
            };
            var s = new ModelSummary
            {
                DocumentTitle = "ABCD_BLK3_ARC (sample)",
                ElementCount = 26114,
                CheckedAt = DateTime.Now,
                DurationMs = 812,
                Levels = levels,
            };
            try { s.Report = SampleReport(levels); s.IndexedElements = 1200; s.RulesVersion = "sample data on the real IFC-SG rules"; }
            catch (Exception ex) { s.RulesError = "Sample report failed: " + ex.Message; }
            return s;
        }

        /// <summary>BLK3-shaped facts on the real rules: proxies with no subtype, open GFA areas, no storeys.</summary>
        private static Core.Checks.PreflightReport SampleReport(List<LevelInfo> levels)
        {
            string dir = System.IO.Path.Combine(AppContext.BaseDirectory, "Rules");
            var rules = Core.Rules.Ruleset.Load(System.IO.Path.Combine(dir, Core.Rules.RulesetLocator.MappingFile),
                System.IO.Path.Combine(dir, Core.Rules.RulesetLocator.ChecklistFile),
                System.IO.Path.Combine(dir, Core.Rules.RulesetLocator.ExportStandardFile));
            var req = new Core.Rules.Requirements(rules.Mapping, rules.Checklist, new Core.Rules.ProjectSetup { Gateway = "Design Gateway" });
            var m = new Core.Checks.ModelFacts { Title = "ABCD_BLK3_ARC", BasePointE = 28450.2, BasePointN = 33120.7, Latitude = 1.35, Longitude = 103.82, PlaceName = "Singapore", ExportViewName = "IFC" };
            for (int i = 0; i < levels.Count; i++)
                m.Levels.Add(new Core.Checks.LevelFact { Id = 100 + i, Name = levels[i].Name, Elevation = levels[i].ElevationMm, ProjectElevationMm = levels[i].ElevationMm });
            long id = 1000;
            for (int i = 0; i < 226; i++)
                m.Elements.Add(new Core.Checks.ElementRecord { Id = id++, CategoryName = "Generic Models", Label = "Planter Box : 600", LevelId = 100,
                    Info = new Core.Rules.IfcInfo { Entity = "IfcBuildingElementProxy", Category = "OST_GenericModel" }, VisibleInExportView = true });
            for (int i = 0; i < 900; i++)
                m.Elements.Add(new Core.Checks.ElementRecord { Id = id++, CategoryName = "Walls", Label = "Basic Wall : 200", LevelId = 101,
                    Info = new Core.Rules.IfcInfo { Entity = "IfcWall", Subtype = "PARTITIONING", Category = "OST_Walls" }, VisibleInExportView = i % 50 != 0, HiddenReason = "Element hidden in the export view" });
            for (int i = 0; i < 60; i++) m.Areas.Add(new Core.Checks.SpatialFact { Id = id++, Placed = true, Area = i < 17 ? 0 : 40, Scheme = "GFA" });
            for (int i = 0; i < 40; i++) m.Rooms.Add(new Core.Checks.SpatialFact { Id = id++, Placed = true, Area = 20, Name = "Room", Number = i.ToString(), LevelId = 101 });
            var audit = new Core.Rules.ParameterAuditResult { Total = 338, Missing = 320, Partial = 0 };
            m.RevitVersion = "2025";
            m.RevitBuild = "25.4.0.32";
            m.ExporterVersion = "25.4.50.6";
            return Core.Checks.PreflightRun.Run(m, req, audit, rules.ExportStandard, Core.Rules.VersionRules.Load(dir));
        }

        public event EventHandler? SelectionChanged { add { } remove { } }

        public async Task<FixResult?> ApplyFixAsync(FixRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(200, cancellationToken);
            return FixResult.Info("Sample: " + request.Kind + " would run in Revit.");
        }

        public Task<InspectResult?> InspectAsync(CancellationToken cancellationToken = default)
        {
            var r = new InspectResult { ElementId = 1001, Label = "Basic Wall : 200", Category = "Walls", IfcClass = "IfcWall", Subtype = "PARTITIONING", ClassNote = "From the category mapping.", SelectedCount = 1 };
            r.Values.Add(new InspectValue { Name = "FireRating", State = "blank", Accepted = new[] { "0", "1/2", "1", "2" }, OnType = true, Hint = "Label", Agencies = "SCDF" });
            r.Values.Add(new InspectValue { Name = "IsExternal", State = "filled", Value = "TRUE", Accepted = new[] { "TRUE", "FALSE" }, Hint = "Boolean", Agencies = "BCA" });
            r.Values.Add(new InspectValue { Name = "Thickness", State = "unbound", ReadOnly = true, Hint = "Length Â· mm", Agencies = "URA" });
            return Task.FromResult<InspectResult?>(r);
        }

        public Task<string?> SetValueAsync(long elementId, string parameter, string value, bool onType, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);

        public Task<TypeTable?> GetTypeTableAsync(string entity, string subtype, CancellationToken cancellationToken = default)
        {
            var t = new TypeTable { Entity = entity, Subtype = subtype };
            t.Columns.Add(new TypeColumn { Name = "FireRating", Accepted = new[] { "0", "1/2", "1", "2" }, Hint = "Label" });
            for (int i = 0; i < 6; i++)
            {
                var row = new TypeRow { TypeId = 500 + i, Label = "Basic Wall : " + (100 + 25 * i), Instances = 20 * (i + 1) };
                row.Values["FireRating"] = i % 2 == 0 ? "" : "1";
                t.Rows.Add(row);
            }
            t.InstanceParameters.Add("IsExternal");
            return Task.FromResult<TypeTable?>(t);
        }

        public Task<FixResult?> SetTypeValuesAsync(IReadOnlyList<TypeEdit> edits, CancellationToken cancellationToken = default) =>
            Task.FromResult<FixResult?>(new FixResult { Changed = true, Message = $"Sample: saved {edits.Count} values." });

        public Task<IReadOnlyList<Core.Project.FileEvidence>?> ScanProjectFilesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Core.Project.FileEvidence>?>(new[]
            {
                new Core.Project.FileEvidence { Name = "Sample Model.rvt", Path = @"C:\Sample\Sample Model.rvt", HasIfcView = true, HasRspSetup = true, BuildingStoreys = 12 },
                new Core.Project.FileEvidence { Name = "P1234-ARC-BLK6.rvt", Path = @"C:\Sample\P1234-ARC-BLK6.rvt", IsLink = true, HasIfcView = true, BuildingStoreys = 14 },
                new Core.Project.FileEvidence { Name = "P1234-ARC-DATUM.rvt", Path = @"C:\Sample\P1234-ARC-DATUM.rvt", IsLink = true },
                new Core.Project.FileEvidence { Name = "P1234-STR-XXXX.rvt", Path = @"C:\Sample\P1234-STR-XXXX.rvt", IsLink = true, Loaded = false },
            });

        public void SimulateEdit() => ModelChanged?.Invoke(this, new ModelChangedEventArgs(42, levelsChanged: false));
    }
}
