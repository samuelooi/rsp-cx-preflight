using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;
using Xunit;
using Xunit.Abstractions;

namespace CxPreflight.Core.Tests;

/// <summary>
/// The pyRevit parameter audit (cxfd/params.py, config.py, checklist.py, ifcclass.py) ported
/// to Core. Each test pins one behaviour of the Python code; ParityTests compares whole runs.
/// </summary>
public class ParameterAuditTests
{
    private readonly ITestOutputHelper _out;

    public ParameterAuditTests(ITestOutputHelper output) => _out = output;

    internal static string RulesDir => Path.Combine(AppContext.BaseDirectory, "Rules");

    internal static Ruleset RealRules() => Ruleset.Load(
        Path.Combine(RulesDir, RulesetLocator.MappingFile),
        Path.Combine(RulesDir, RulesetLocator.ChecklistFile));

    // A tiny mapping and checklist with the shapes of the real files.
    private const string MappingJson = """
    {
      "metadata": {"latest_mapping_date": "2025-12-01"},
      "parameters": [
        {"property_name": "FireRating", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["SCDF"], "discipline": "ARC"},
        {"property_name": "FireRating", "ifc_entity": "IfcDoor", "applies_to": ["DOOR"], "agency": ["scdf", "BCA"], "discipline": "ARC"},
        {"property_name": "IsExternal ", "ifc_entity": "IfcWall", "applies_to": ["PARTITIONING"], "agency": ["BCA"], "discipline": "ARC"},
        {"property_name": "PipeSize", "ifc_entity": "IfcPipeSegment", "applies_to": ["RIGIDSEGMENT"], "agency": ["PUB"], "discipline": "MEP"},
        {"property_name": "SpaceName", "ifc_entity": "IfcSpace", "applies_to": ["SPACE"], "agency": ["URA"], "discipline": "ARC"}
      ],
      "ifc_types": [{"ifc_entity": "IfcWall", "subtype_id": "parapet"}],
      "space_values": {}
    }
    """;

    private const string ChecklistJson = """
    {
      "meta": {"rules_version": "t", "cop_edition": "3.1", "mapping_version": "m"},
      "components": [
        {"name": "Space", "representations": [
          {"rep_id": "SPACE.1", "ifc_entity": "IfcSpace", "subtypes": [{"name": "SPACE"}], "revit_category": "Rooms / Areas",
           "params": [
             {"name": "OccupancyType", "rule_id": "R-SPACE.1-OccupancyType", "agencies": ["URA"], "type": "Label"},
             {"name": "AmendmentStatus", "rule_id": "R-SPACE.1-AmendmentStatus", "conditional": "Amendment submissions only"},
             {"name": "GFAType", "rule_id": "R-SPACE.1-GFAType"}
           ]}
        ]}
      ],
      "requirements": [
        {"id": "URA-DG-1", "gateway": "DG", "items": [{"in_arc_scope": true, "representations": [
          {"param_rule_ids": ["R-SPACE.1-OccupancyType", "R-SPACE.1-AmendmentStatus"]}]}]},
        {"id": "URA-CG-1", "gateway": "CG", "items": [{"in_arc_scope": true, "representations": [
          {"param_rule_ids": ["R-SPACE.1-GFAType"]}]}]},
        {"id": "URA-DG-2", "gateway": "DG", "items": [{"in_arc_scope": false, "representations": [
          {"param_rule_ids": ["R-SPACE.1-GFAType"]}]}]}
      ]
    }
    """;

    private static readonly CategoryNames Cats = new(new Dictionary<string, string>
    {
        ["rooms"] = "OST_Rooms", ["areas"] = "OST_Areas", ["walls"] = "OST_Walls", ["doors"] = "OST_Doors",
    });

    private static Ruleset Small() => new(CxMapping.Parse(MappingJson), Checklist.Parse(ChecklistJson), "", "");

    private static ProjectSetup Setup(string? gateway = null, bool amendment = false, string[]? disciplines = null) =>
        new() { Gateway = gateway, Amendment = amendment, Disciplines = disciplines };

    // ── ifcclass ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("IfcWallType.PARAPET", "IfcWall", "PARAPET")]
    [InlineData("IfcWallStandardCase", "IfcWall", "")]
    [InlineData("IfcBuildingElementProxy", "IfcBuildingElementProxy", "")]
    [InlineData(" ifcSlabType . baseslab ", "ifcSlab", "BASESLAB")]
    [InlineData("Dont Export", "DontExport", "")]
    [InlineData("NotExported", "DontExport", "")]
    [InlineData("", "", "")]
    public void ParseExportAs_matches_python(string text, string entity, string pre)
    {
        Assert.Equal((entity, pre), IfcClass.ParseExportAs(text));
    }

    [Fact]
    public void Resolve_prefers_instance_then_type_then_category()
    {
        var m = Small().Mapping;
        Assert.Equal("Export to IFC As (instance)",
            IfcClass.Resolve(new ElementFacts { Category = "OST_Walls", InstanceExportAs = "IfcDoor", TypeExportAs = "IfcSlab" }, m).Source);
        var t = IfcClass.Resolve(new ElementFacts { Category = "OST_Walls", TypeExportAs = "IfcWallType.PARAPET" }, m);
        Assert.Equal(("IfcWall", "PARAPET", "Export Type to IFC As (type)"), (t.Entity, t.Subtype, t.Source));
        var c = IfcClass.Resolve(new ElementFacts { Category = "OST_Walls" }, m);
        Assert.Equal(("IfcWall", (string?)null, "Category default"), (c.Entity, c.Subtype, c.Source));
        Assert.Equal("Unknown category", IfcClass.Resolve(new ElementFacts { Category = "OST_Foo" }, m).Source);
    }

    [Fact]
    public void Resolve_takes_first_valid_subtype_and_keeps_first_raw_candidate()
    {
        var m = Small().Mapping;
        var f = new ElementFacts { Category = "OST_Walls", ObjectTypeValues = new[] { "junk", "Partitioning" }, InstancePredefined = "PARAPET" };
        Assert.Equal("PARTITIONING", IfcClass.Resolve(f, m).Subtype);

        var g = IfcClass.Resolve(new ElementFacts { Category = "OST_Walls", ObjectTypeValues = new[] { "USERDEFINED", "junk" } }, m);
        Assert.Null(g.Subtype);
        Assert.Equal("JUNK", g.RawSubtype);
    }

    [Fact]
    public void Resolve_uses_category_default_subtype_only_for_the_category_class()
    {
        var m = Small().Mapping;
        Assert.Equal("DOOR", IfcClass.Resolve(new ElementFacts { Category = "OST_Doors" }, m).Subtype);
        Assert.Null(IfcClass.Resolve(new ElementFacts { Category = "OST_Doors", InstanceExportAs = "IfcWall" }, m).Subtype);
    }

    [Theory]
    [InlineData("No", null, true)]
    [InlineData("Don't Export", null, true)]
    [InlineData("Yes", "No", false)]   // the instance's Yes decides
    [InlineData("By Type", "No", true)]
    [InlineData(null, null, false)]
    public void Export_flag_matches_python(string? inst, string? type, bool excluded)
    {
        Assert.Equal(excluded, IfcClass.ExportFlagSaysNo(new ElementFacts { InstanceExportFlag = inst, TypeExportFlag = type }));
    }

    // ── config / checklist ────────────────────────────────────────────────

    [Fact]
    public void Mapping_merges_agencies_and_normalises_them()
    {
        var m = Small().Mapping;
        Assert.Equal(new[] { "BCA", "SCDF" }, m.Required("IfcDoor", "door").Single().Agency);
        Assert.Equal("NParks", Agencies.Normalize(" nparks "));
        Assert.Contains("PARAPET", m.Subtypes("IfcWall"));
    }

    [Fact]
    public void Checklist_decides_for_arc_elements_it_covers()
    {
        var r = new Requirements(Small().Mapping, Small().Checklist, Setup("Design Gateway"));
        // Space is covered: the checklist's DG rule replaces the mapping's ARC SpaceName; amendment-only rule skipped.
        Assert.Equal(new[] { "OccupancyType" }, r.Required("IfcSpace", "space").Select(p => p.PropertyName));
        // Wall is not covered: the mapping decides (name trimmed).
        Assert.Equal(new[] { "FireRating", "IsExternal" }, r.Required("IfcWall", "PARTITIONING").Select(p => p.PropertyName.Trim()));
    }

    [Fact]
    public void Gateway_amendment_and_not_applicable_change_what_is_required()
    {
        var cl = Small().Checklist;
        var both = new Requirements(Small().Mapping, cl, Setup());
        Assert.Equal(new[] { "GFAType", "OccupancyType" }, both.Required("IfcSpace", "SPACE").Select(p => p.PropertyName));

        var amend = new Requirements(Small().Mapping, cl, Setup("Design Gateway", amendment: true));
        Assert.Equal(new[] { "AmendmentStatus", "OccupancyType" }, amend.Required("IfcSpace", "SPACE").Select(p => p.PropertyName));

        var na = Setup("Design Gateway");
        na.ChecklistStatus["URA-DG-1"] = "na";
        var r = new Requirements(Small().Mapping, cl, na);
        Assert.Empty(r.Required("IfcSpace", "SPACE"));
        Assert.Equal(new[] { "OccupancyType" }, r.NotApplicable("IfcSpace", "SPACE"));
    }

    [Fact]
    public void Disciplines_scope_the_mapping_and_switch_off_the_checklist()
    {
        var r = new Requirements(Small().Mapping, Small().Checklist, Setup(disciplines: new[] { "MEP" }));
        Assert.False(r.Arc);
        Assert.Empty(r.Required("IfcWall", "PARTITIONING"));
        Assert.Equal(new[] { "PipeSize" }, ParameterAudit.ExpectedCategories(r, Cats, null).Keys);
    }

    // ── audit ─────────────────────────────────────────────────────────────

    [Fact]
    public void Audit_reports_missing_partial_and_complete_in_python_order()
    {
        var req = new Requirements(Small().Mapping, Small().Checklist, Setup("Design Gateway"));
        var index = new[]
        {
            new IfcInfo { Entity = "IfcWall", Category = "OST_GenericModel", Subtype = "PARTITIONING" },
            new IfcInfo { Entity = "IfcSpace", Category = "OST_Rooms", Subtype = "SPACE" },
        };
        var bindings = new[]
        {
            new ParameterBinding("FireRating", true, new[] { "OST_Walls", "OST_Doors", "OST_GenericModel" }, isShared: true),
            new ParameterBinding("IsExternal", false, new[] { "OST_Walls" }, isShared: false),
            new ParameterBinding("OccupancyType", true, new[] { "OST_Rooms" }, isShared: true),
        };

        var res = ParameterAudit.Run(req, bindings, Cats, index);

        Assert.Equal((4, 1, 2), (res.Total, res.Missing, res.Partial));
        Assert.Equal(AuditStatus.Fail, res.Status);
        Assert.Equal(new[] { "PipeSize", "IsExternal", "OccupancyType", "FireRating" }, res.Rows.Select(r => r.Name));
        var ext = res.Rows[1];
        Assert.Equal(("Type", "No (project param)", "GenericModel"), (ext.Binding, ext.Shared, ext.MissingCategories));
        var occ = res.Rows[2];
        Assert.Equal(AuditStatus.Warn, occ.Status);
        Assert.Equal("Areas", occ.MissingCategories); // the checklist names "Rooms / Areas"
        Assert.Equal("Space (checklist)", occ.UsedBy);
        Assert.Equal("IfcDoor, IfcWall", res.Rows[3].UsedBy);
        Assert.Equal("4 CX parameters in scope: 1 not in the project, 2 bound but missing categories.", res.Headline);
    }

    [Fact]
    public void Later_duplicate_binding_wins_as_in_python()
    {
        var req = new Requirements(Small().Mapping, null, Setup(disciplines: new[] { "MEP" }));
        var res = ParameterAudit.Run(req, new[]
        {
            new ParameterBinding("PipeSize", true, new[] { "OST_PipeCurves", "OST_FlexPipeCurves" }, true),
            new ParameterBinding("PipeSize", true, new[] { "OST_PipeCurves" }, true),
        }, Cats, null);
        Assert.Equal("FlexPipeCurves", res.Rows.Single().MissingCategories);
    }

    // ── the real rules files ──────────────────────────────────────────────

    [Fact]
    public void Real_rules_load()
    {
        Ruleset r = RealRules();
        Assert.Equal(637, r.Mapping.Params.Count);
        Assert.Equal("2025-12-01", r.Mapping.MappingDate);
        Assert.NotNull(r.Checklist);
        Assert.Equal(101, r.Checklist!.Requirements.Count);
        Assert.Equal(52, r.Checklist.Components.Count);
    }

    [Fact]
    public void Real_rules_empty_model_reports_every_parameter_missing()
    {
        Ruleset r = RealRules();
        foreach (string? gw in new[] { null, "Design Gateway", "Construction Gateway" })
        {
            var req = new Requirements(r.Mapping, r.Checklist, Setup(gw));
            var res = ParameterAudit.Run(req, Array.Empty<ParameterBinding>(), Cats, Array.Empty<IfcInfo>());
            _out.WriteLine($"{gw ?? "no gateway"}: {res.Headline}");
            Assert.Equal(res.Total, res.Missing);
            Assert.True(res.Total > 100);
        }
    }

    [Fact]
    public void MiniJson_round_trips()
    {
        const string text = "{\"a\":[1,2.5,-300,true,false,null],\"b\":\"x\\\"y\\u00e9\\n\",\"c\":{}}";
        object? v = MiniJson.Parse(text);
        Assert.Equal(text.Replace("\\u00e9", "é"), MiniJson.Write(v));
        Assert.Throws<FormatException>(() => MiniJson.Parse("{\"a\":1,}"));
    }
}
