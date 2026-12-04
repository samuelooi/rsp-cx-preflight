using CxPreflight.Core.Checks;
using CxPreflight.Core.Project;
using CxPreflight.Core.Rules;
using Xunit;

namespace CxPreflight.Core.Tests;

/// <summary>P3: the .cxproject folder, model identity (shared with CX Radar), blank rules and project readiness.</summary>
public class ProjectTests
{
    // ── Model identity: must match Radar's FNV-1a over UTF-16 code units ──

    [Fact]
    public void Hash32_is_fnv1a()
    {
        Assert.Equal(0x811c9dc5u, ModelIdentity.Hash32(""));
        Assert.Equal(0xe40c292cu, ModelIdentity.Hash32("a"));
        Assert.Equal(0xbf9cf968u, ModelIdentity.Hash32("foobar"));
    }

    [Fact]
    public void Sketch_similarity_tells_the_same_model_from_another()
    {
        var a = Enumerable.Range(0, 2000).Select(i => "G" + i).ToList();
        var mostlySame = a.Take(1800).Concat(Enumerable.Range(5000, 200).Select(i => "G" + i)).ToList();
        var other = Enumerable.Range(9000, 2000).Select(i => "G" + i).ToList();
        var sa = ModelIdentity.Sketch(a);
        Assert.Equal(ModelIdentity.SketchSize, sa.Count);
        Assert.Equal(1.0, ModelIdentity.Similarity(sa, ModelIdentity.Sketch(a)));
        Assert.True(ModelIdentity.Similarity(sa, ModelIdentity.Sketch(mostlySame)) > 0.35);
        Assert.True(ModelIdentity.Similarity(sa, ModelIdentity.Sketch(other)) < 0.12);
        Assert.Null(ModelIdentity.Similarity(sa, null));
    }

    // ── project.json ──────────────────────────────────────────────────────

    [Fact]
    public void Project_round_trips_and_keeps_Radars_fields()
    {
        const string radar = """
        {"format":"rsp-ifcsg-project","version":2,"project":{"code":"P1","name":"Tower","lots":["MK1"],"files":[]},
         "submission":{"gateway":"construction","authorities":["URA"]},"models":[{"id":"m1","radarOnly":true}],"radarExtra":{"x":1}}
        """;
        var p = CxProject.Parse(radar);
        Assert.Equal("construction", p.Gateway);
        p.Edition = "3.1";
        p.BimLeads.Add("alice");
        p.Files.Add(new ProjectFile { Id = "f1", Name = "P1-RSP-AR-BLK6", Role = FileRoles.Exported });
        p.Files.Add(new ProjectFile { Id = "f2", Name = "P1-RSP-AR-DATUM", Role = FileRoles.Datum });
        p.Optional.Add(new OptionalParam { Parameter = "IsExternal", Reason = "no facade", By = "alice", At = "2026-12-01" });
        p.BlankRules.Add(new BlankRule { Id = "r1", Parameter = "FireRating", Entity = "IfcWall", WhenSource = "revit", WhenName = "Material", WhenValue = "Paint" });

        string json = p.ToJson(new DateTime(2026, 12, 4, 10, 0, 0));
        Assert.Contains("radarExtra", json);
        Assert.Contains("radarOnly", json);
        Assert.Contains("MK1", json);
        Assert.Contains("P1-RSP-AR-BLK6.ifc", json);       // Radar's expected files: exported ones only
        Assert.DoesNotContain("P1-RSP-AR-DATUM.ifc", json);

        var back = CxProject.Parse(json);
        Assert.Equal("3.1", back.Edition);
        Assert.Equal(new[] { "alice" }, back.BimLeads);
        Assert.Equal(2, back.Files.Count);
        Assert.Equal(FileRoles.Datum, back.Files[1].Role);
        Assert.Equal("IsExternal", back.Optional.Single().Parameter);
        Assert.Equal("Material", back.BlankRules.Single().WhenName);
        Assert.Equal("f3", back.NextFileId());
        Assert.Equal("r2", back.NextRuleId());
    }

    [Fact]
    public void Rights_follow_the_roles()
    {
        var p = CxProject.New("P1", "");
        Assert.True(p.CanEditSetup("anyone"));                  // no BIM Lead yet: whoever sets it up
        p.BimLeads.Add("Alice");
        p.ProjectArchitects.Add("bob");
        Assert.True(p.CanEditSetup("alice"));
        Assert.True(p.CanEditForm("BOB"));
        Assert.False(p.CanEditSetup("bob"));
        Assert.False(p.CanEditForm("carol"));
    }

    [Fact]
    public void Store_creates_saves_and_finds_the_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cxp-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            string root = ProjectStore.Create(dir, "P1");
            Assert.False(ProjectStore.IsProjectFolder(root));      // a project once project.json is in it
            var p = CxProject.New("P1", "Tower");
            ProjectStore.Save(root, p, DateTime.Now);
            Assert.True(ProjectStore.IsProjectFolder(root));
            Assert.Equal("Tower", ProjectStore.Load(root).Name);
            Assert.Equal(root, ProjectStore.Discover(Path.Combine(dir, "model.rvt")));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    // ── File setup (K-40, K-41) ───────────────────────────────────────────

    [Fact]
    public void Roles_are_preset_from_name_and_export_evidence()
    {
        Assert.Equal(FileRoles.Datum, FileSetup.Preset(new FileEvidence { Name = "P1-RSP-AR-BIM-DATUM", HasIfcView = true }).Role);
        Assert.Equal(FileRoles.Reference, FileSetup.Preset(new FileEvidence { Name = "P1-RSP-AR-BIM-XXXX", HasIfcView = true }).Role);
        Assert.Equal(FileRoles.Reference, FileSetup.Preset(new FileEvidence { Name = "P1-RSP-AR-BIM-BLK6", Loaded = false }).Role);
        Assert.Equal(FileRoles.Exported, FileSetup.Preset(new FileEvidence { Name = "P1-RSP-AR-BIM-BLK6", StoredIfcGuids = 10 }).Role);
        Assert.Equal(FileRoles.Reference, FileSetup.Preset(new FileEvidence { Name = "P1-RSP-AR-BIM-BLK6" }).Role);
        Assert.Equal("AR", FileSetup.DisciplineCode("ABCD-RSP-AR-BIM-BLK6-XX-906000"));
        Assert.Equal("BLK6", FileSetup.Block("ABCD-RSP-AR-BIM-BLK6-XX-906000"));
    }

    // ── Blank rules (K-49) and optional parameters (K-47) ─────────────────

    private static BlankRule PaintRule() => new()
    {
        Id = "r1", Parameter = "FireRating", Entity = "IfcWall", WhenSource = "revit", WhenName = "Material", WhenOp = "is", WhenValue = "paint",
    };

    [Fact]
    public void Blank_rule_guards()
    {
        var none = new List<string>();
        Assert.Null(BlankRules.Problem(PaintRule(), none));
        var r = PaintRule(); r.Parameter = "Thickness";
        Assert.Contains("measured", BlankRules.Problem(r, none));
        Assert.Contains("mandatory", BlankRules.Problem(PaintRule(), new List<string> { "FireRating" }));
        r = PaintRule(); r.WhenSource = "cx"; r.WhenName = "FireRating";
        Assert.Contains("depend on the parameter", BlankRules.Problem(r, none));
        r = PaintRule(); r.WhenValue = " ";
        Assert.NotNull(BlankRules.Problem(r, none));
    }

    private static ElementRecord Wall(long id, string? material)
    {
        var e = new ElementRecord { Id = id, CategoryName = "Walls", Label = "Basic Wall : 200", Info = new IfcInfo { Entity = "IfcWall", Subtype = "PARTITIONING", Category = "OST_Walls" } };
        if (material != null) e.Extra["Material"] = material;
        return e;
    }

    [Fact]
    public void Blank_rule_accepts_only_where_the_condition_holds()
    {
        var rules = new[] { PaintRule() };
        Assert.Equal("r1", BlankRules.Accepting(rules, Wall(1, "Paint"), "FireRating")?.Id);
        Assert.Null(BlankRules.Accepting(rules, Wall(2, "Brick"), "FireRating"));
        Assert.Null(BlankRules.Accepting(rules, Wall(3, null), "FireRating"));       // its own deciding value is blank
        Assert.Null(BlankRules.Accepting(rules, Wall(4, "Paint"), "IsExternal"));
    }

    [Fact]
    public void Fill_skips_optional_parameters_and_counts_accepted_blanks()
    {
        var cfg = CxMapping.Parse("""
        {"metadata": {}, "parameters": [
          {"property_name": "FireRating", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["SCDF"], "discipline": "ARC", "property_type": "Label"},
          {"property_name": "IsExternal", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["BCA"], "discipline": "ARC", "property_type": "Boolean"}
        ], "ifc_types": [], "space_values": {}}
        """);
        var req = new Requirements(cfg, null, new ProjectSetup { Gateway = "Design Gateway" });
        var blank = new ParamValue { State = "blank" };
        var m = new ModelFacts();
        foreach (var (id, mat) in new[] { (1L, "Paint"), (2L, "Brick") })
        {
            var w = Wall(id, mat);
            w.Values["FireRating"] = blank;
            w.Values["IsExternal"] = blank;
            m.Elements.Add(w);
        }

        FillBar plain = StageBuilder.Fill(m, req);
        Assert.Equal(4, plain.Total);
        Assert.Equal(4, plain.Missing);

        var project = CxProject.New("P1", "");
        project.Optional.Add(new OptionalParam { Parameter = "IsExternal", Reason = "x" });
        project.BlankRules.Add(PaintRule());
        FillBar f = StageBuilder.Fill(m, req, ProjectPolicy.From(project, project.OptionalKey));
        Assert.Equal(2, f.Total);                 // IsExternal is optional: not counted
        Assert.Equal(1, f.Accepted);              // the painted wall
        Assert.Equal(1, f.Missing);               // the brick wall
        Assert.Equal(1, f.ByRule["r1"]);
        Assert.Contains("IsExternal", f.Optional);
    }

    [Fact]
    public void Optional_list_out_of_sync_is_noticed()
    {
        var project = CxProject.New("P1", "");
        project.Optional.Add(new OptionalParam { Parameter = "B" });
        project.Optional.Add(new OptionalParam { Parameter = "A" });
        Assert.False(ProjectPolicy.From(project, "A|B").OptionalOutOfSync);
        Assert.True(ProjectPolicy.From(project, "A").OptionalOutOfSync);
        Assert.True(ProjectPolicy.From(project, null).OptionalOutOfSync);
        Assert.False(ProjectPolicy.None.OptionalOutOfSync);
    }

    // ── Project readiness ─────────────────────────────────────────────────

    private static ModelRecord Rec(string id, int percent, int exported, params (string Name, double Mm)[] storeys)
    {
        var r = new ModelRecord { Id = id, Percent = percent, Exported = exported, CheckedAt = "2026-12-03T09:00:00", Edition = "3.1" };
        foreach (var s in storeys) r.Levels.Add((s.Name, s.Mm, true));
        return r;
    }

    [Fact]
    public void Project_percent_weighs_files_and_compares_storeys_and_guids()
    {
        var p = CxProject.New("P1", "");
        p.Edition = "3.1";
        p.Files.Add(new ProjectFile { Id = "f1", Name = "A-BLK1", Role = FileRoles.Exported });
        p.Files.Add(new ProjectFile { Id = "f2", Name = "A-BLK2", Role = FileRoles.Exported });
        p.Files.Add(new ProjectFile { Id = "f3", Name = "A-DATUM", Role = FileRoles.Datum });
        p.Files.Add(new ProjectFile { Id = "f4", Name = "A-OLD", Role = FileRoles.Exported, Active = false });
        var records = new List<ModelRecord>
        {
            Rec("f1", 100, 300, ("L1", 0), ("L2", 4000)),
            Rec("f2", 50, 100, ("L1", 0), ("L2", 4200)),
            Rec("f3", 0, 0, ("L1", 0), ("L2", 4000)),
        };
        var guids = new Dictionary<string, HashSet<string>> { ["f1"] = new() { "g1", "g2" }, ["f2"] = new() { "g2", "g3" } };
        var pr = ProjectReadiness.Build(p, records, id => guids.TryGetValue(id, out var g) ? g : new HashSet<string>(), new DateTime(2026, 12, 4));

        Assert.Equal(88, pr.Percent);              // (300·100 + 100·50) / 400 = 87.5
        Assert.Equal(3, pr.Files.Count);           // the inactive file is left out
        var storeys = pr.Issues.Single(i => i.Id == "storeys_datum");
        Assert.Contains("A-BLK2: L2", storeys.More);
        Assert.DoesNotContain("A-BLK1", storeys.More);
        Assert.Equal("1 elements", pr.Issues.Single(i => i.Id == "guids_across").Detail);
        Assert.DoesNotContain(pr.Issues, i => i.Id == "not_checked");

        p.Files[1].Weight = 300;                    // the BIM Lead's weight replaces the element count
        pr = ProjectReadiness.Build(p, records, _ => new HashSet<string>(), new DateTime(2026, 12, 20));
        Assert.Equal(75, pr.Percent);
        Assert.Contains(pr.Issues, i => i.Id == "not_checked");
    }

    [Fact]
    public void Project_percent_waits_for_a_record()
    {
        var p = CxProject.New("P1", "");
        p.Files.Add(new ProjectFile { Id = "f1", Name = "A", Role = FileRoles.Exported });
        Assert.Null(ProjectReadiness.Build(p, new List<ModelRecord>(), _ => new HashSet<string>(), DateTime.Now).Percent);
    }

    // ── The log (K-68) ────────────────────────────────────────────────────

    [Fact]
    public void Log_counts_active_minutes_and_splits_sessions_after_a_gap()
    {
        var log = new ProjectLog();
        var t0 = new DateTime(2026, 12, 4, 9, 0, 0);
        log.Activity("A", t0);
        log.Activity("A", t0.AddMinutes(10));
        log.Activity("A", t0.AddMinutes(40));        // 30-minute gap: a new session
        log.EndSession(t0.AddMinutes(41));
        var lines = log.Take(t0.AddMinutes(41));
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.StartsWith("{", l));
    }
}
