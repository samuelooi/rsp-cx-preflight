using CxPreflight.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace CxPreflight.Core.Tests;

/// <summary>COP 3.1 and COP 4 rules side by side, and the file's disciplines.</summary>
public class EditionTests
{
    private readonly ITestOutputHelper _out;

    public EditionTests(ITestOutputHelper output) => _out = output;

    private static IReadOnlyDictionary<string, Ruleset> Editions() => RulesetLocator.LoadEditions(ParameterAuditTests.RulesDir);

    private static Dictionary<string, ParameterCatalogue> Catalogues() =>
        Editions().ToDictionary(kv => kv.Key, kv => kv.Value.Catalogue!);

    [Fact]
    public void Both_editions_load_with_their_parameter_lists()
    {
        var ed = Editions();
        Assert.Equal(new[] { "3.1", "4" }, ed.Keys.OrderBy(k => k));
        Assert.Equal("3.1", ed["3.1"].Mapping.CopEdition);
        // Both editions come from RSP CX Mapping.xlsx (its change log's latest date).
        Assert.True(ed["3.1"].Mapping.IsRsp && ed["4"].Mapping.IsRsp);
        Assert.Equal("2026-12-01", ed["3.1"].Mapping.MappingDate);
        Assert.Equal("2026-12-01", ed["4"].Mapping.MappingDate);
        Assert.Null(ed["3.1"].Checklist);       // the ARC checklist is built from the COP 4 mapping
        Assert.NotNull(ed["4"].Checklist);
        Assert.Equal(371, ed["3.1"].Catalogue!.ByName.Count);
        Assert.Equal(368, ed["4"].Catalogue!.ByName.Count);
        Assert.Equal(336, ed["3.1"].Catalogue!.CxParams.Count()); // without the 35 RSP parameters
        Assert.True(ed["4"].Catalogue!.IsCx("FuelType"));
        Assert.False(ed["3.1"].Catalogue!.IsCx("FuelType"));
    }

    [Theory]
    [InlineData("ABCD-RSP-AR-BIM-BLK3-XX-903000_detached", "ARC")]
    [InlineData("ABCD-RSP-ST-BIM-BLK3-XX-903000", "STR")]
    [InlineData("ABCD-XYZ-ME-BIM-B1", "MEP")]
    [InlineData("BLK3 central", null)]
    public void Discipline_from_the_file_name(string title, string? expected) =>
        Assert.Equal(expected, Disciplines.FromFileName(title));

    [Fact]
    public void Model_key_drops_local_and_detached_suffixes()
    {
        Assert.Equal("ABCD-RSP-AR-BIM-BLK3-XX-903000", FileSettingsStore.ModelKey("ABCD-RSP-AR-BIM-BLK3-XX-903000_detached"));
        Assert.Equal("ABCD-RSP-AR-BIM-BLK3-XX-903000", FileSettingsStore.ModelKey("ABCD-RSP-AR-BIM-BLK3-XX-903000_jtan.rvt", "jtan"));
    }

    [Fact]
    public void Settings_round_trip_and_win_over_detection()
    {
        string path = Path.Combine(Path.GetTempPath(), "cxpf-settings-" + Guid.NewGuid() + ".json");
        try
        {
            FileSettingsStore.Set("ABCD-RSP-AR-BIM-BLK3-XX-903000_detached", new FileSettings { Edition = "4", Disciplines = new() { "ARC", "External Works" } }, path);
            FileSettings s = FileSettingsStore.Get("ABCD-RSP-AR-BIM-BLK3-XX-903000", path);
            Assert.Equal("4", s.Edition);
            Assert.Equal(new[] { "ARC", "External Works" }, s.Disciplines);

            var evidence = new EditionEvidence { Edition = "3.1" };
            FileScope set = FileScope.Resolve("ABCD-RSP-AR-BIM-BLK3", s, new ProjectSetup(), evidence);
            Assert.Equal(("4", "set by you"), (set.Edition, set.EditionSource));
            FileScope auto = FileScope.Resolve("ABCD-RSP-AR-BIM-BLK3", new FileSettings(), new ProjectSetup(), evidence);
            Assert.Equal("3.1", auto.Edition);
            Assert.Equal(new[] { "ARC" }, auto.Disciplines);
            Assert.Equal("from the file name", auto.DisciplineSource);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Discipline_scope_keeps_parameters_another_discipline_shares()
    {
        var m = Editions()["3.1"].Mapping;
        var arc = new Scope(null, new[] { "ARC" });
        // ALS_GreeneryFeatures: External Works and ARC rows. ConstructionMethod on IfcWall: ARC and STR.
        Assert.Contains(m.Params, p => p.PropertyName == "ALS_GreeneryFeatures" && arc.Allows(p) && p.Disciplines.Contains("External Works"));
        Assert.DoesNotContain(m.Params, p => arc.Allows(p) && !p.Disciplines.Contains("ARC"));
    }

    [Fact]
    public void Edition_detection_reads_the_bound_parameters()
    {
        var cat = Catalogues();
        // The COP 4 SPT file (22 Sep 2026, v10) keeps the COP 3.1 GUIDs, so only names tell the editions apart.
        Assert.DoesNotContain(cat["4"].CxParams, p => cat["3.1"].ByName.TryGetValue(p.Name, out var q) && q.Guid != p.Guid);
        var only31 = cat["3.1"].CxParams.Select(p => p.Name).Where(n => !cat["4"].IsCx(n)).Take(2).ToList();
        string b4 = cat["4"].CxParams.Select(p => p.Name).First(n => !cat["3.1"].IsCx(n));
        string both = cat["4"].CxParams.First(p => cat["3.1"].IsCx(p.Name)).Name;   // counts for neither
        var bindings = new[]
        {
            new ParameterBinding(only31[0], true, Array.Empty<string>(), true, cat["3.1"].ByName[only31[0]].Guid),
            new ParameterBinding(only31[1], true, Array.Empty<string>(), true, cat["3.1"].ByName[only31[1]].Guid),
            new ParameterBinding(both, true, Array.Empty<string>(), true, cat["4"].ByName[both].Guid),
            new ParameterBinding(b4, true, Array.Empty<string>(), true, cat["4"].ByName[b4].Guid),
        };
        EditionEvidence ev = EditionEvidence.Detect(bindings, cat);
        Assert.Equal("3.1", ev.Edition);
        Assert.Equal("2 COP 3.1-only, 1 COP 4-only", ev.Describe());
    }

    [Fact]
    public void Annotate_flags_bindings_from_the_other_editions_file()
    {
        var real = Catalogues();
        string old = real["3.1"].CxParams.Select(p => p.Name).First(n => !real["4"].IsCx(n));
        // The real files share GUIDs now; give "Both" a different GUID per edition to test the flag.
        const string both = "Both";
        var cat = new Dictionary<string, ParameterCatalogue>
        {
            ["3.1"] = new("3.1", "", real["3.1"].ByName.Values.Append(new CatalogueParam { Name = both, Group = "ARC", Guid = Guid.NewGuid() })),
            ["4"] = new("4", "", real["4"].ByName.Values.Append(new CatalogueParam { Name = both, Group = "ARC", Guid = Guid.NewGuid() })),
        };
        var bindings = new List<ParameterBinding>
        {
            new(both, true, Array.Empty<string>(), true, cat["3.1"].ByName[both].Guid),
            new(old, true, Array.Empty<string>(), true, cat["3.1"].ByName[old].Guid),
        };
        var result = new ParameterAuditResult { Rows = new[] { new AuditRow { Name = both }, new AuditRow { Name = "FuelType" } }, Total = 2 };
        ParameterAudit.Annotate(result, bindings, cat, new FileScope { Edition = "4" });
        Assert.Equal("COP 3.1 + COP 4", result.Rows[0].Editions);
        Assert.StartsWith("bound from the COP 3.1 file", result.Rows[0].GuidNote);
        Assert.Equal("COP 4 only", result.Rows[1].Editions);
        Assert.Equal(1, result.WrongEditionGuid);
        Assert.Equal(old, result.OtherEditionBound.Single().Name);
    }

    /// <summary>BLK3 (an Architecture file) under each edition, ARC only, against its real bindings.</summary>
    [Fact]
    public void Blk3_by_edition_architecture_only()
    {
        string? path = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fixtures", "parity"), "*BLK3*.pyrevit.json").FirstOrDefault();
        if (path == null) { _out.WriteLine("No BLK3 fixture."); return; }
        ParityFixture f = ParityFixture.FromJson(File.ReadAllText(path));
        var cat = Catalogues();
        EditionEvidence ev = EditionEvidence.Detect(f.Bindings, cat);
        _out.WriteLine($"Detected from the bindings: {ev.Edition ?? "none"} ({ev.Describe()})");
        Assert.Equal("3.1", ev.Edition);

        foreach (var (edition, rules) in Editions().OrderBy(kv => kv.Key))
        {
            var setup = ProjectSetup.FromLog(f.Log);
            setup.Disciplines = new[] { "ARC" };
            var req = new Requirements(rules.Mapping, rules.Checklist, setup);
            var audit = ParameterAudit.Run(req, f.Bindings, new CategoryNames(f.CategoryNames), f.ExpandedIndex());
            ParameterAudit.Annotate(audit, f.Bindings, cat, new FileScope { Edition = edition, Disciplines = setup.Disciplines });
            _out.WriteLine($"COP {edition}, ARC only: {audit.Headline} Bound but {CopEditions.Label(CopEditions.Other(edition))}-only: {audit.OtherEditionBound.Count}.");
            foreach (var g in audit.Rows.GroupBy(r => r.Editions))
                _out.WriteLine($"   {g.Key}: {g.Count()}" + (g.Count() <= 25 ? " · " + string.Join(", ", g.Select(r => r.Name)) : ""));
            _out.WriteLine("   bound, other edition only: " + string.Join(", ", audit.OtherEditionBound.Select(p => p.Name)));

            // Nothing STR or MEP only.
            var strOrMepOnly = rules.Mapping.Params.GroupBy(p => p.PropertyName)
                .Where(g => g.All(p => !p.Disciplines.Contains("ARC") && !p.Disciplines.Contains("External Works")))
                .Select(g => g.Key).ToHashSet();
            var checklistNames = req.ChecklistParamNames();
            Assert.DoesNotContain(audit.Rows, r => strOrMepOnly.Contains(r.Name) && !checklistNames.Contains(r.Name));
            Assert.Equal(edition == "4", audit.Rows.Any(r => r.Name == "FuelType"));
    }
        }

    [Fact]
    public void Unknown_edition_is_flagged_not_silently_cop4()
        {
            FileScope s = FileScope.Resolve("UWCSEA-RSP-AR", new FileSettings(), new ProjectSetup(), new EditionEvidence());
            Assert.False(s.EditionKnown);
            FileScope set = FileScope.Resolve("UWCSEA-RSP-AR", new FileSettings { Edition = "3.1" }, new ProjectSetup(), new EditionEvidence());
            Assert.True(set.EditionKnown);
            Assert.Equal("3.1", set.Edition);
        }

    [Theory]
    [InlineData("ABCD-BLK6_detached_jdoe")]
    [InlineData("ABCD-BLK6_jdoe_detached")]
    [InlineData("ABCD-BLK6_jdoe.rvt")]
    public void Model_key_drops_suffixes_in_any_order(string title) =>
            Assert.Equal("ABCD-BLK6", FileSettingsStore.ModelKey(title, "jdoe"));

    [Fact]
    public void Settings_saved_under_an_old_detached_key_are_found()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cxp_" + System.Guid.NewGuid().ToString("N") + ".json");
            System.IO.File.WriteAllText(path, """{"ABCD-BLK6_detached": {"edition": "3.1"}}""");
            try { Assert.Equal("3.1", FileSettingsStore.Get("ABCD-BLK6_detached", path).Edition); }
            finally { System.IO.File.Delete(path); }
        }
    }
