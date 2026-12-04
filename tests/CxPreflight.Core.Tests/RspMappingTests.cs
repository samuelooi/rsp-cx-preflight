using CxPreflight.Core.Json;
using CxPreflight.Core.Rules;
using Xunit;

namespace CxPreflight.Core.Tests;

/// <summary>The parameter audit against RSP CX Mapping.xlsx: Excel categories, gateway, built-ins, Type/Instance.</summary>
public class RspMappingTests
{
    /// <summary>A two-parameter RSP mapping: Width on doors (DG, Type) and on rooms (Built In); Notes with no gateway yet.</summary>
    private const string Json = """
    {
      "metadata": {"source": "RSP CX Mapping", "cop_edition": "4"},
      "ifc_types": [],
      "parameters": [
        {"property_name": "Width", "ifc_entity": "IfcDoor", "applies_to": ["N.A"], "agency": ["BCA"],
         "discipline": "ARC", "disciplines": ["ARC"], "revit_categories": ["Doors"],
         "rsp_rows": [{"discipline": "ARC", "gateway": "DG", "kind": "Type", "cop": "3.1"}]},
        {"property_name": "Width", "ifc_entity": "IfcSpace", "applies_to": ["N.A"], "agency": ["URA"],
         "discipline": "ARC", "disciplines": ["ARC"], "revit_categories": ["Rooms", "Void"],
         "rsp_rows": [{"discipline": "ARC", "gateway": "DG", "kind": "Built In", "cop": "3.1"}]},
        {"property_name": "Area", "ifc_entity": "IfcSpace", "applies_to": ["N.A"], "agency": ["URA"],
         "discipline": "ARC", "disciplines": ["ARC"], "revit_categories": ["Rooms"],
         "rsp_rows": [{"discipline": "ARC", "gateway": "CG", "kind": "Built In", "cop": "3.1"}]},
        {"property_name": "Notes", "ifc_entity": "IfcDoor", "applies_to": ["N.A"], "agency": ["BCA"],
         "discipline": "ARC", "disciplines": ["ARC"], "revit_categories": ["Doors"],
         "rsp_rows": [{"discipline": "ARC", "gateway": "", "kind": "", "cop": "4"}]},
        {"property_name": "Fuel", "ifc_entity": "IfcDoor", "applies_to": ["N.A"], "agency": ["BCA"],
         "discipline": "MEP", "disciplines": ["MEP"], "revit_categories": ["Doors"],
         "rsp_rows": [{"discipline": "MEP", "gateway": "DG", "kind": "", "cop": "4"}]}
      ],
      "space_values": {}
    }
    """;

    private static readonly CategoryNames Cats = new(new Dictionary<string, string>
    {
        ["doors"] = "OST_Doors", ["rooms"] = "OST_Rooms", ["walls"] = "OST_Walls",
    });

    private static ParameterAuditResult Audit(string? gateway, IEnumerable<ParameterBinding> bindings, IReadOnlyCollection<IfcInfo>? index = null)
    {
        var setup = new ProjectSetup { Gateway = gateway, Disciplines = new[] { "ARC" } };
        var req = new Requirements(CxMapping.Parse(Json), null, setup);
        return ParameterAudit.Run(req, bindings, Cats, index ?? Array.Empty<IfcInfo>());
    }

    [Fact]
    public void Categories_come_from_the_excel_not_the_ifc_class()
    {
        // Width bound to Doors only: the Excel also lists Rooms (and "Void", which isn't a Revit category).
        var r = Audit("Design Gateway", new[] { new ParameterBinding("Width", true, new[] { "OST_Doors" }, true) });
        AuditRow w = r.Rows.Single(x => x.Name == "Width");
        Assert.Equal(AuditStatus.Warn, w.Status);
        Assert.Equal("Rooms", w.MissingCategories);
        Assert.Equal("", w.MissingFromModel);
        Assert.Equal(new[] { "Void" }, r.UnknownExcelCategories);
        Assert.Equal("RSP CX Mapping", r.Source);
    }

    [Fact]
    public void Model_elements_that_export_as_the_class_add_their_category()
    {
        // A wall exported as IfcDoor needs the door parameters too, flagged as coming from the model.
        var index = new[] { new IfcInfo { Entity = "IfcDoor", Category = "OST_Walls" } };
        var r = Audit("Design Gateway", new[] { new ParameterBinding("Width", true, new[] { "OST_Doors", "OST_Rooms" }, true) }, index);
        AuditRow w = r.Rows.Single(x => x.Name == "Width");
        Assert.Equal("Walls", w.MissingCategories);
        Assert.Equal("Walls", w.MissingFromModel);
    }

    [Fact]
    public void Only_rows_tagged_with_the_gateway_are_required()
    {
        var none = Array.Empty<ParameterBinding>();
        var dg = Audit("Design Gateway", none);
        Assert.Equal(new[] { "Width" }, dg.Rows.Select(x => x.Name));   // Area is CG; Notes has no gateway
        Assert.Equal(new[] { "Notes" }, dg.NoGatewayYet);
        var cg = Audit("Construction Gateway", none);
        Assert.Equal(new[] { "Area" }, cg.Rows.Select(x => x.Name));
        var unset = Audit(null, none);                                     // no gateway set: DG and CG rows
        Assert.Equal(new[] { "Area", "Width" }, unset.Rows.Select(x => x.Name).OrderBy(n => n));
        Assert.DoesNotContain(unset.Rows, x => x.Name == "Fuel");          // MEP row, ARC file
    }

    [Fact]
    public void Built_in_parameters_need_no_binding_and_type_is_guidance()
    {
        var r = Audit(null, Array.Empty<ParameterBinding>());
        AuditRow area = r.Rows.Single(x => x.Name == "Area");
        Assert.True(area.BuiltIn);
        Assert.Equal(AuditStatus.Pass, area.Status);
        // Width: Type on doors, Built In on rooms -> still a shared parameter to load.
        AuditRow width = r.Rows.Single(x => x.Name == "Width");
        Assert.Equal(AuditStatus.Fail, width.Status);
        Assert.Equal("Type, Built In", width.ExcelKind);
        Assert.Equal(1, r.Missing);
    }

    [Fact]
    public void Cop4_rules_drop_what_cop4_dropped()
    {
        var ed = RulesetLocator.LoadEditions(ParameterAuditTests.RulesDir);
        var dropped = ed["4"].Mapping.Meta.Strs("dropped_parameters").ToList();
        Assert.Contains("Litre", dropped);
        Assert.DoesNotContain(ed["4"].Mapping.Params, p => p.PropertyName == "Litre");
        Assert.Contains(ed["3.1"].Mapping.Params, p => p.PropertyName == "Litre");
        Assert.Contains(ed["4"].Mapping.Params, p => p.PropertyName == "FuelType");
        Assert.DoesNotContain(ed["3.1"].Mapping.Params, p => p.PropertyName == "FuelType");
        Assert.All(ed["4"].Mapping.Params, p => Assert.NotNull(p.RspRows));
    }

    [Fact]
    public void Injection_loads_missing_and_extends_partial()
    {
        // Width bound to Doors only (needs Rooms too); Area built in; with a gateway unset, nothing else.
        var r = Audit(null, new[] { new ParameterBinding("Width", true, new[] { "OST_Doors" }, true) });
        var spt = ParameterCatalogue.Parse("4", """
            <SharedParametersConfig><Parameters>
              <Parameter GUID="2e780877-e369-412e-9ce5-36eceb85a2b7" Name="Width" Group="ARC" UnitType="autodesk.spec.aec:length-2.0.0"
                         IsInstance="True" GroupUnder="autodesk.parameter.group:ifc-1.0.0" />
            </Parameters></SharedParametersConfig>
            """);
        var plan = InjectionPlan.From(r, spt, "4");
        InjectionItem w = Assert.Single(plan.Items);
        Assert.True(w.Extend);
        Assert.Equal(new[] { "OST_Rooms" }, w.Categories);

        // Not bound at all: loaded from the SPT definition, with every expected category.
        var missing = InjectionPlan.From(Audit(null, Array.Empty<ParameterBinding>()), spt, "4");
        InjectionItem m = Assert.Single(missing.Items);
        Assert.False(m.Extend);
        Assert.Equal(Guid.Parse("2e780877-e369-412e-9ce5-36eceb85a2b7"), m.Guid);
        Assert.Equal("autodesk.spec.aec:length-2.0.0", m.Spec);
        Assert.Equal(new[] { "OST_Doors", "OST_Rooms" }, m.Categories);
        Assert.Empty(missing.NoDefinition);

        // No SPT definition: can't be loaded, listed instead.
        var none = InjectionPlan.From(Audit(null, Array.Empty<ParameterBinding>()), null, "4");
        Assert.Empty(none.Items);
        Assert.Equal(new[] { "Width" }, none.NoDefinition);
    }

    [Fact]
    public void Cop4_spt_has_the_excel_categories_and_checklist_has_no_litre()
    {
        var ed = RulesetLocator.LoadEditions(ParameterAuditTests.RulesDir);
        var spt = ed["4"].Catalogue!;
        Assert.Contains("Stairs", spt.ByName["NumberOfRiser"].Categories);   // from the Excel
        Assert.Contains("Runs", spt.ByName["NumberOfRiser"].Categories);     // from the SPT file
        Assert.Contains("Model Groups", spt.ByName["ChamferRadius"].Categories);
        Assert.Equal("autodesk.spec:spec.int64-2.0.0", spt.ByName["NumberOfRiser"].Spec);
        Assert.Equal(Guid.Parse("42ef7b51-b4c5-434b-bb42-dbd25edc0b40"), spt.ByName["PrefabricatedReinforcementCage"].Guid);
        Assert.DoesNotContain(ed["4"].Checklist!.Rules.Values, h => h.Rule.Str("name") == "Litre");
    }

    [Fact]
    public void Spt_names_are_trimmed()
    {
        var ed = RulesetLocator.LoadEditions(ParameterAuditTests.RulesDir);
        Assert.True(ed["4"].Catalogue!.ByName.ContainsKey("BasePlateMaterial"));
    }
}
