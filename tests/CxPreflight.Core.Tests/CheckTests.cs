using CxPreflight.Core.Checks;
using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;
using Xunit;

namespace CxPreflight.Core.Tests;

/// <summary>
/// The pyRevit checks (cxfd/checks.py, ifcexport.py) ported to Core. Each test pins one
/// behaviour of the Python code; ParityTests compares whole runs on real models.
/// </summary>
public class CheckTests
{
    private const string MappingJson = """
    {
      "metadata": {},
      "parameters": [
        {"property_name": "FireRating", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["SCDF"], "discipline": "ARC", "property_type": "Label", "accepted_values": ["0", "1/2", "1", "2"]},
        {"property_name": "IsExternal", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["BCA"], "discipline": "ARC", "property_type": "Boolean"},
        {"property_name": "Thickness", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["URA"], "discipline": "ARC", "property_type": "Length", "unit": "mm", "range": [50, 600]},
        {"property_name": "SpaceName", "ifc_entity": "IfcSpace", "applies_to": ["SPACE"], "agency": ["URA"], "discipline": "ARC", "property_type": "Label", "accepted_values": ["Refer to Space Values sheet"]},
        {"property_name": "Grade", "ifc_entity": "IfcBeam", "applies_to": ["BEAM"], "agency": ["BCA"], "discipline": "STR", "property_type": "Label", "accepted_values": ["A", "B", "C", "D", "E"]}
      ],
      "ifc_types": [{"ifc_entity": "IfcBuildingElementProxy", "subtype_id": "PLANTER"}],
      "space_values": {"SpaceName": ["Balcony", "Kitchen"]}
    }
    """;

    private static readonly CxMapping Cfg = CxMapping.Parse(MappingJson);
    private static Requirements Req() => new(Cfg, null, new ProjectSetup { Gateway = "Design Gateway" });
    private static CxParam P(string name) => Cfg.Params.First(p => p.PropertyName == name);
    private static ParamValue Filled(string text, ParamStorage st = ParamStorage.String, double? n = null) =>
        new() { State = "filled", Text = text, Storage = st, Number = n };

    private static ElementRecord Wall(long id, params (string, ParamValue)[] values)
    {
        var e = new ElementRecord
        {
            Id = id, UniqueId = "u" + id, CategoryName = "Walls", Label = "Basic Wall : 200",
            Info = new IfcInfo { Entity = "IfcWall", Subtype = "PARTITIONING", Category = "OST_Walls" },
        };
        foreach (var (k, v) in values) e.Values[k] = v;
        return e;
    }

    // ── validate ──────────────────────────────────────────────────────────

    [Fact]
    public void Validate_matches_python()
    {
        Assert.Equal((true, (string?)null), PreflightChecks.Validate(Cfg, P("FireRating"), Filled(" 1/2 ")));
        Assert.Equal((false, "0 / 1/2 / 1 / 2"), PreflightChecks.Validate(Cfg, P("FireRating"), Filled("3")));
        Assert.Equal((false, "one of 5 accepted values"), PreflightChecks.Validate(Cfg, P("Grade"), Filled("Z")));
        Assert.Equal((false, "TRUE or FALSE"), PreflightChecks.Validate(Cfg, P("IsExternal"), Filled("yes")));
        Assert.True(PreflightChecks.Validate(Cfg, P("IsExternal"), new ParamValue { State = "filled", Text = "FALSE", IsYesNo = true }).Ok);
        // The range is checked against the raw stored number (internal units for doubles), as pyRevit does.
        Assert.True(PreflightChecks.Validate(Cfg, P("Thickness"), Filled("1,00", ParamStorage.String)).Ok);
        Assert.Equal((false, "from 50 to 600"), PreflightChecks.Validate(Cfg, P("Thickness"), Filled("0.66 ft", ParamStorage.Double, 0.66)));
        Assert.Equal((false, "a number from 50 to 600"), PreflightChecks.Validate(Cfg, P("Thickness"), Filled("thick")));
        // "Refer to Space Values sheet" resolves to the sheet.
        Assert.True(PreflightChecks.Validate(Cfg, P("SpaceName"), Filled("kitchen")).Ok);
        Assert.False(PreflightChecks.Validate(Cfg, P("SpaceName"), Filled("Garage")).Ok);
    }

    [Theory]
    [InlineData(50, "50")]
    [InlineData(0.5, "0.5")]
    [InlineData(1000000, "1e+06")]
    [InlineData(123456.7, "123457")]
    [InlineData(0.00001, "1e-05")]
    public void Python_g_format(double v, string expected) => Assert.Equal(expected, Py.G(v));

    // ── scan ──────────────────────────────────────────────────────────────

    [Fact]
    public void Scan_counts_filled_blank_unbound_not_required_and_invalid()
    {
        var m = new ModelFacts();
        m.Elements.Add(Wall(1, ("FireRating", Filled("1")), ("IsExternal", Filled("TRUE")), ("Thickness", Filled("200"))));
        m.Elements.Add(Wall(2, ("FireRating", Filled("9")), ("IsExternal", new ParamValue { State = "blank" })));
        m.Elements.Add(Wall(3));
        m.NotRequired["u3"] = new HashSet<string> { "Thickness" };
        m.Elements.Add(new ElementRecord { Id = 4, Info = new IfcInfo { Entity = "IfcWall", Category = "OST_Walls" } });               // no subtype
        m.Elements.Add(new ElementRecord { Id = 5, Info = new IfcInfo { Entity = "IfcWall", Subtype = "PARTITIONING", Excluded = true } });

        var (comp, vals, ag) = PreflightChecks.Scan(m, Req());

        var row = comp.Rows.Single();
        // elements, slots, filled, not required, blank, unbound, %
        Assert.Equal(new[] { "IfcWall.PARTITIONING", "3", "9", "4", "1", "1", "3", "56%" }, row.Cells.Take(8));
        Assert.Equal("IsExternal (2), FireRating (1), Thickness (1)", row.Cells[8]);
        Assert.Equal(new long[] { 2, 3 }, row.Ids);
        Assert.Equal(CheckStatus.Fail, comp.Status);
        Assert.Equal("55.6% complete: 5 of 9 required values filled or marked not required, across 1 IFC classes.", comp.Headline);
        Assert.Contains(comp.Notes, n => n.StartsWith("1 elements of CX classes have no recognised subtype"));

        Assert.Equal(new[] { "FireRating", "9", "0 / 1/2 / 1 / 2", "IfcWall.PARTITIONING", "1" }, vals.Rows.Single().Cells);
        Assert.Equal(new[] { "BCA", "3", "1", "2", "0", "33%" }, ag.Rows[0].Cells);
        Assert.Equal(new[] { "SCDF", "3", "1", "1", "1", "33%" }, ag.Rows[1].Cells);
        Assert.Equal(new[] { "URA", "3", "2", "1", "0", "67%" }, ag.Rows[2].Cells);
    }

    [Fact]
    public void Scan_with_nothing_in_scope_is_info()
    {
        var (comp, _, _) = PreflightChecks.Scan(new ModelFacts(), Req());
        Assert.Equal(CheckStatus.Info, comp.Status);
        Assert.Equal("No elements in this model map to an IFC-SG class in scope.", comp.Headline);
    }

    // ── mapping ───────────────────────────────────────────────────────────

    [Fact]
    public void Mapping_flags_proxies_bad_subtypes_and_in_place()
    {
        var m = new ModelFacts();
        IfcInfo I(string ent, string? st = null, string raw = "") => new() { Entity = ent, Subtype = st, RawSubtype = raw, Category = "OST_GenericModel" };
        m.Elements.Add(new ElementRecord { Id = 1, CategoryName = "Generic Models", Label = "Box : A", Info = I("IfcBuildingElementProxy") });
        m.Elements.Add(new ElementRecord { Id = 2, CategoryName = "Generic Models", Label = "Box : A", Info = I("IfcBuildingElementProxy"), IsInPlace = true });
        m.Elements.Add(new ElementRecord { Id = 3, CategoryName = "Walls", Label = "W", Info = I("IfcWall", raw: "JUNK") });
        m.Elements.Add(new ElementRecord { Id = 4, CategoryName = "Walls", Label = "W", Info = I("IfcWall") });
        m.Elements.Add(new ElementRecord { Id = 5, CategoryName = "Foo", Label = "F", Info = I("") });
        m.Elements.Add(new ElementRecord { Id = 6, CategoryName = "Ducts", Label = "D", Info = I("IfcDuctSegment") });
        m.Elements.Add(new ElementRecord { Id = 7, CategoryName = "Walls", Label = "W", Info = new IfcInfo { Entity = "IfcWall", Excluded = true } });

        CheckResult r = PreflightChecks.Mapping(m, Cfg);

        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Equal(new[] { "Exports as IfcBuildingElementProxy with no CX subtype", "Generic Models", "Box : A", "IfcBuildingElementProxy", "2" }, r.Rows[0].Cells);
        Assert.Equal("Subtype \"JUNK\" is not valid for IfcWall", r.Rows[1].Cells[0]);
        Assert.Equal(new[] { CheckStatus.Fail, CheckStatus.Fail, CheckStatus.Warn, CheckStatus.Warn, CheckStatus.Info }, r.Rows.Select(x => x.Status));
        Assert.Equal((3.0, 2.0, 1.0), (r.Count("fail"), r.Count("warn"), r.Count("excluded")));
        Assert.Equal("Not in the IFC-SG mapping (not checked by CX): IfcDuctSegment (1)", r.Notes[0]);
        Assert.Equal(new long[] { 1, 2, 3, 4 }, PreflightChecks.Misclassified(r).OrderBy(x => x));
    }

    // ── rooms ─────────────────────────────────────────────────────────────

    [Fact]
    public void Rooms_flags_unplaced_open_unnamed_and_duplicates()
    {
        var m = new ModelFacts();
        m.Rooms.Add(new SpatialFact { Id = 1, Placed = true, Area = 10, Name = "Lobby", Number = "1", LevelId = 9 });
        m.Rooms.Add(new SpatialFact { Id = 2, Placed = true, Area = 10, Name = "", Number = "1", LevelId = 9 });
        m.Rooms.Add(new SpatialFact { Id = 3, Placed = true, Area = 0, Name = "Store", Number = "2", LevelId = 9 });
        m.Rooms.Add(new SpatialFact { Id = 4, Placed = false });
        m.Areas.Add(new SpatialFact { Id = 5, Placed = true, Area = 0, Scheme = "GFA" });
        m.Areas.Add(new SpatialFact { Id = 6, Placed = true, Area = 5, Scheme = "GFA" });

        CheckResult r = PreflightChecks.Rooms(m);

        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Equal("4 rooms checked, 6 with issues. Area schemes: GFA (2).", r.Headline);
        Assert.Contains(r.Rows, x => x.Cells[0] == "Not enclosed area (GFA)" && x.Ids.SequenceEqual(new long[] { 5 }));
        Assert.Contains(r.Rows, x => x.Cells[0] == "Duplicate room number on the same level" && x.Ids.Count == 2);
        // Rooms 1 and 2 share a number, 3 is open, 4 unplaced, area 5 open: only area 6 is clean.
        Assert.Equal((1, 6), PreflightChecks.ValidSpaces(m, r));
    }

    // ── levels and coordinates ────────────────────────────────────────────

    [Fact]
    public void Levels_need_a_storey_and_svy21_coordinates()
    {
        var m = new ModelFacts { BasePointE = 0, BasePointN = 0 };
        m.Levels.Add(new LevelFact { Id = 1, Name = "L1", Elevation = 0 });
        m.Elements.Add(new ElementRecord { Id = 10, LevelId = 1 });
        CheckResult r = PreflightChecks.LevelsAndCoordinates(m);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Contains(r.Rows, x => x.Cells[1] == "Not a building storey but hosts 1 elements; they export into the storey below");
        Assert.Contains(r.Rows, x => x.Cells[1] == "No level is marked as a building storey");
        Assert.False(PreflightChecks.CoordinatesOk(r));

        var ok = new ModelFacts { BasePointE = 30000, BasePointN = 30000, Latitude = 1.3, Longitude = 103.8, PlaceName = "Singapore" };
        ok.Levels.Add(new LevelFact { Id = 1, Name = "L1", IsBuildingStory = true, ProjectElevationMm = 0 });
        ok.Levels.Add(new LevelFact { Id = 2, Name = "L1b", IsBuildingStory = true, Elevation = 0.001, ProjectElevationMm = 0.4 });
        CheckResult r2 = PreflightChecks.LevelsAndCoordinates(ok);
        Assert.Equal(CheckStatus.Warn, r2.Status); // same elevation as another storey
        Assert.Contains(r2.Rows, x => x.Cells[1] == "Same elevation as storey \"L1\" (0 mm)");
        Assert.True(PreflightChecks.CoordinatesOk(r2));
        Assert.Equal("2 levels (2 building storeys). Project base point E 30000.0, N 30000.0.", r2.Headline);
    }

    // ── GUIDs, export, export settings ────────────────────────────────────

    [Fact]
    public void Guids_find_copies_and_missing()
    {
        var m = new ModelFacts();
        m.Elements.Add(new ElementRecord { Id = 1, IfcGuid = "A" });
        m.Elements.Add(new ElementRecord { Id = 2, IfcGuid = "A" });
        m.Elements.Add(new ElementRecord { Id = 3 });
        m.TypeGuids.Add((7, "T"));
        m.TypeGuids.Add((8, "T"));
        CheckResult r = PreflightChecks.Guids(m);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.Equal("2 elements share an IfcGUID; 1 have none stored.", r.Headline);
        Assert.Equal(3, r.Rows.Count);
    }

    [Fact]
    public void Export_groups_hidden_cx_elements_first()
    {
        var m = new ModelFacts { ExportViewName = "IFC" };
        m.Elements.Add(new ElementRecord { Id = 1, CategoryName = "Walls", Info = new IfcInfo { Entity = "IfcWall" }, VisibleInExportView = false, HiddenReason = "Element hidden in the export view" });
        m.Elements.Add(new ElementRecord { Id = 2, CategoryName = "Ducts", Info = new IfcInfo { Entity = "IfcDuctSegment" }, VisibleInExportView = false, HiddenReason = "Workset hidden by default" });
        m.Elements.Add(new ElementRecord { Id = 3, CategoryName = "Walls", Info = new IfcInfo { Entity = "IfcWall" }, VisibleInExportView = true });
        m.Elements.Add(new ElementRecord { Id = 4, CategoryName = "Rooms", Info = new IfcInfo { Entity = "IfcSpace", Category = "OST_Rooms" } });
        CheckResult r = PreflightChecks.Export(m, Cfg);
        Assert.Equal("Export view \"IFC\": 1 of 2 CX elements will not export, 1 other elements left out.", r.Headline);
        Assert.Equal(new[] { CheckStatus.Warn, CheckStatus.Info }, r.Rows.Select(x => x.Status));
    }

    [Fact]
    public void Export_fails_without_a_3d_view_named_IFC()
    {
        var m = new ModelFacts();
        m.ExportViewCandidates.Add("IFC Export");
        m.Elements.Add(new ElementRecord { Id = 1, CategoryName = "Walls", Info = new IfcInfo { Entity = "IfcWall" } });
        CheckResult r = PreflightChecks.Export(m, Cfg);
        Assert.Equal(CheckStatus.Fail, r.Status);
        Assert.StartsWith("No 3D view named \"IFC\"", r.Headline);
        Assert.Equal(new[] { CheckStatus.Fail, CheckStatus.Info }, r.Rows.Select(x => x.Status));
        Assert.Equal("IFC Export", r.Rows[1].Cells[1]);
    }

    [Fact]
    public void Export_settings_pick_the_closest_setup()
    {
        var standard = MiniJson.Parse("""{"IFCVersion": 30, "ExportBaseQuantities": true, "CategoryMapping": null, "ProjectAddress": {"AssignAddressToBuilding": true}, "_source_setup": "x"}""").Obj()!;
        var m = new ModelFacts();
        m.ExportSetups["RSP"] = new Dictionary<string, object?> { ["Name"] = "RSP", ["IFCVersion"] = "30", ["ExportBaseQuantities"] = "True", ["ProjectAddress"] = "{\"AssignAddressToBuilding\":true}" };
        m.ExportSetups["Other"] = new Dictionary<string, object?> { ["Name"] = "Other", ["IFCVersion"] = 25.0 };
        CheckResult ok = PreflightChecks.ExportSettings(m, standard);
        Assert.Equal(CheckStatus.Pass, ok.Status);
        Assert.Equal("Setup \"RSP\" matches the RSP standard.", ok.Headline);

        m.ExportSetups["RSP"]["ExportBaseQuantities"] = false;
        CheckResult bad = PreflightChecks.ExportSettings(m, standard);
        Assert.Equal(CheckStatus.Fail, bad.Status);
        Assert.Equal(new[] { "RSP", "ExportBaseQuantities", "True", "False" }, bad.Rows.Single().Cells);

        Assert.Equal(CheckStatus.Warn, PreflightChecks.ExportSettings(new ModelFacts(), standard).Status);
    }

    // ── the run and the stages (K-52) ─────────────────────────────────────

    private static ModelFacts ReadyModel()
    {
        var m = new ModelFacts { BasePointE = 30000, BasePointN = 30000, ExportViewName = "IFC", RevitVersion = "2025", RevitBuild = "25.4.0", ExporterVersion = "25.4.50.6" };
        m.Levels.Add(new LevelFact { Id = 1, Name = "1st Storey_BLK6", IsBuildingStory = true });
        m.ExportSetups["RSP"] = new Dictionary<string, object?> { ["Name"] = "RSP", ["IFCVersion"] = 30.0, ["ExportUserDefinedPsetsFileName"] = @"D:\mine.txt" };
        var w = Wall(1, ("FireRating", Filled("1")), ("IsExternal", Filled("TRUE")), ("Thickness", Filled("200")));
        w.VisibleInExportView = true;
        m.Elements.Add(w);
        return m;
    }

    private static readonly IDictionary<string, object?> Standard =
        MiniJson.Parse("""{"IFCVersion": 30, "ExportUserDefinedPsetsFileName": "C:\\Users\\someone\\IFC+SG Property Sets.txt"}""").Obj()!;

    [Fact]
    public void Stages_go_in_order_and_ready_needs_every_stage()
    {
        var m = ReadyModel();
        PreflightReport ok = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, VersionRules.Load("nowhere"));
        Assert.True(ok.Stages.IsReady, string.Join("; ", ok.Stages.Stages.SelectMany(s => s.Items).Where(i => i.Status == CheckStatus.Fail).Select(i => i.Detail)));
        Assert.Equal("READY", ok.Verdict);
        // The property set path differs, but K-53 makes it a warning only.
        Assert.Contains(ok.Stages.Warnings, w => w.Id == "pset_path");

        var audit = new ParameterAuditResult { Total = 3, Missing = 1 };
        PreflightReport rep = PreflightRun.Run(m, Req(), audit, Standard, VersionRules.Load("nowhere"));
        Assert.Equal("STAGE 1 OF 3", rep.Verdict);
        Assert.Equal("parameters", rep.Stages.Next!.Id);
    }

    [Fact]
    public void Old_exporter_blocks_and_links_the_download()
    {
        var m = ReadyModel();
        m.ExporterVersion = "25.4.50.5";
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, VersionRules.Load("nowhere"));
        StageItem v = rep.Stages.Next!;
        Assert.Equal(("versions", FixKind.OpenLink), (v.Id, v.Fix));
        Assert.Contains("github.com/Autodesk/revit-ifc", v.Url);

        m.ExporterVersion = "25.4.50.10";   // compared as numbers, not text
        m.RevitVersion = "2026";            // no minimum set: reported, not blocked
        Assert.True(PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, VersionRules.Load("nowhere")).Stages.IsReady);
    }

    [Fact]
    public void No_storeys_and_odd_names_only_warn()
    {
        var m = ReadyModel();
        m.Levels.Clear();
        m.Levels.Add(new LevelFact { Id = 7, Name = "L1", IsBuildingStory = false });
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.True(rep.Stages.IsReady);                                  // K-14
        Assert.Contains(rep.Stages.Warnings, w => w.Id == "storeys");
    }

    [Fact]
    public void Score_weighs_to_100_and_reaches_it_only_when_ready()
    {
        var m = ReadyModel();
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.Equal(100, rep.Stages.Score.Sum(p => p.Weight));
        Assert.True(rep.Stages.IsReady);
        Assert.Equal(100, rep.Stages.Percent);

        m.Elements.Add(Wall(9, ("FireRating", Filled("1")), ("IsExternal", Filled("TRUE"))));   // one value missing
        rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.False(rep.Stages.IsReady);
        Assert.InRange(rep.Stages.Percent, 1, 99);
    }

    [Fact]
    public void Classification_lists_categories_then_family_types()
    {
        var m = ReadyModel();
        for (int i = 10; i < 13; i++)
        {
            var w = Wall(i);
            w.Label = i < 12 ? "Basic Wall : Plain" : "Basic Wall : Odd";
            w.Info = new IfcInfo { Entity = "IfcWall", Category = "OST_Walls", RawSubtype = i < 12 ? "" : "BOGUS" };
            m.Elements.Add(w);
        }
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        StageItem item = rep.Stages.Stages[1].Items[0];
        Assert.Equal(CheckStatus.Fail, item.Status);
        BreakdownGroup walls = Assert.Single(item.Breakdown);
        Assert.Equal(("Walls", 3), (walls.Name, walls.Count));
        Assert.Equal(new[] { "Basic Wall : Plain", "Basic Wall : Odd" }, walls.Rows.Select(r => r.Label));
        Assert.Equal("IfcWall: no subtype", walls.Rows[0].Note);
        Assert.Equal("IfcWall: subtype \"BOGUS\" not valid", walls.Rows[1].Note);
    }

    [Fact]
    public void Hidden_cx_elements_block_unless_cut_by_the_section_box()
    {
        var m = ReadyModel();
        var hidden = Wall(2, ("FireRating", Filled("1")), ("IsExternal", Filled("TRUE")), ("Thickness", Filled("200")));
        hidden.VisibleInExportView = false;
        hidden.HiddenReason = "Cut by section box or crop, or removed by a view filter";
        hidden.HiddenDetail = "Outside the section box";
        m.Elements.Add(hidden);
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.True(rep.Stages.IsReady);                                  // A-08: the section box may split the export
        Assert.Contains(rep.Stages.Warnings, w => w.Id == "export_view_box");

        hidden.HiddenDetail = null;                                       // no section box: say so, don't blame it
        rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.Contains(rep.Stages.Warnings, w => w.Id == "export_view_undrawn");
        Assert.DoesNotContain(rep.Stages.Warnings, w => w.Id == "export_view_box");

        hidden.HiddenReason = "Category hidden in the export view";
        rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.Equal(("export_view", FixKind.FixExportView), (rep.Stages.Next!.Id, rep.Stages.Next.Fix));
    }

    [Fact]
    public void Fill_bar_counts_the_export_view_and_ignores_not_required_marks()
    {
        var m = ReadyModel();
        var gap = Wall(3, ("FireRating", Filled("1")));
        gap.VisibleInExportView = true;
        m.Elements.Add(gap);
        var outside = Wall(4);
        outside.VisibleInExportView = false;
        outside.HiddenReason = "Cut by section box or crop, or removed by a view filter";
        m.Elements.Add(outside);
        m.NotRequired["u3"] = new HashSet<string> { "IsExternal" };   // pyRevit mark: no longer counts (K-54)

        FillBar f = StageBuilder.Fill(m, Req());
        Assert.Equal((2, 6, 4, 0, 2), (f.Elements, f.Total, f.Filled, f.Accepted, f.Missing));
        Assert.Equal(new long[] { 3 }, f.GapIds);
        var rep = PreflightRun.Run(m, Req(), new ParameterAuditResult { Total = 3 }, Standard, null);
        Assert.Equal(("values", FixKind.OpenFill), (rep.Stages.Next!.Id, rep.Stages.Next.Fix));
    }

    [Fact]
    public void Reset_keeps_file_paths_and_the_name()
    {
        var standard = MiniJson.Parse("""{"IFCVersion": 30, "ExportBaseQuantities": true, "ExportUserDefinedPsetsFileName": "C:\\x.txt", "_source_setup": "s"}""").Obj()!;
        var setup = new Dictionary<string, object?> { ["Name"] = "Mine", ["IFCVersion"] = 25.0, ["ExportBaseQuantities"] = true, ["ExportUserDefinedPsetsFileName"] = "D:\\y.txt", ["Extra"] = 1.0 };
        var (s, changed) = PreflightChecks.ResetToStandard(standard, setup);
        Assert.Equal(new[] { "IFCVersion" }, changed);
        Assert.Equal((30.0, "Mine", "D:\\y.txt", 1.0), (s["IFCVersion"], s["Name"], s["ExportUserDefinedPsetsFileName"], s["Extra"]));
    }

    [Theory]
    [InlineData("1st Storey_BLK6", null)]
    [InlineData("1ST STOREY 1500 _BLK1", "1st Storey_BLK1")]
    [InlineData("L02_BLK6", "2nd Storey_BLK6")]
    [InlineData("LEVEL 11", "11th Storey")]
    [InlineData("3", "3rd Storey")]
    [InlineData("SWITCHROOM_BLK6", null)]
    [InlineData("B8_DATUM", null)]
    [InlineData("ROOF", null)]
    public void Storey_names_offer_the_standard(string name, string? offer)
    {
        if (offer == null && StoreyNames.IsStandard(name)) return;
        Assert.False(StoreyNames.IsStandard(name));
        Assert.Equal(offer, StoreyNames.Suggest(name));
    }

    [Fact]
    public void Storey_name_offers_never_clash()
    {
        var levels = new List<LevelFact>
        {
            new() { Id = 1, Name = "L1", IsBuildingStory = true, Elevation = 0 },
            new() { Id = 2, Name = "LEVEL 1", IsBuildingStory = true, Elevation = 1 },
            new() { Id = 3, Name = "L2", IsBuildingStory = true, Elevation = 2 },
            new() { Id = 4, Name = "3rd Storey", IsBuildingStory = false, Elevation = 3 },
            new() { Id = 5, Name = "L3", IsBuildingStory = true, Elevation = 4 },
            new() { Id = 6, Name = "11th Storey", IsBuildingStory = true, Elevation = 5 },
        };
        var c = StoreyNames.Check(levels);
        Assert.Equal(new long[] { 1, 2, 3, 5 }, c.Select(x => x.LevelId));
        Assert.Equal(new string?[] { null, null, "2nd Storey", null }, c.Select(x => x.Suggested));
    }

    [Fact]
    public void Ifc_guid_matches_the_exporter_encoding()
    {
        Assert.Equal("0000000000000000000000", IfcGuid.Compress(Guid.Empty));
        Assert.Equal("3$$$$$$$$$$$$$$$$$$$$$", IfcGuid.Compress(Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff")));
        // The last 3 bytes are the last 4 characters: 0x40 = 64 = "10" in base 64.
        Assert.Equal("0000000000000000000010", IfcGuid.Compress(Guid.Parse("00000000-0000-0000-0000-000000000040")));
        var g = Guid.NewGuid();
        Assert.Equal(g, IfcGuid.Expand(IfcGuid.Compress(g)));
    }
}
