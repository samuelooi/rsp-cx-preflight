using System;
using System.Collections.Generic;
using System.Linq;

namespace CxPreflight.Core.Rules
{
    /// <summary>
    /// What the Revit layer reads from one element (and its type) to work out its IFC class.
    /// Plain strings, so the resolver runs in tests without Revit.
    /// </summary>
    public sealed class ElementFacts
    {
        /// <summary>Built-in category name, e.g. "OST_Walls"; "" for a custom category.</summary>
        public string Category { get; set; } = "";
        /// <summary>"Export to IFC As" on the instance (IFC_EXPORT_ELEMENT_AS), trimmed.</summary>
        public string InstanceExportAs { get; set; } = "";
        /// <summary>"Export Type to IFC As" on the type (IFC_EXPORT_ELEMENT_TYPE_AS), trimmed.</summary>
        public string TypeExportAs { get; set; } = "";
        /// <summary>Value string of "Export to IFC" on the instance, or null when it has no value.</summary>
        public string? InstanceExportFlag { get; set; }
        /// <summary>Value string of "Export Type to IFC" on the type, or null when it has no value or there is no type.</summary>
        public string? TypeExportFlag { get; set; }
        /// <summary>
        /// Non-empty string values of the ObjectType parameters, in the exporter's order:
        /// for each name in <see cref="IfcClass.ObjectTypeParamNames"/>, the instance then the type.
        /// </summary>
        public IReadOnlyList<string> ObjectTypeValues { get; set; } = Array.Empty<string>();
        /// <summary>IFC Predefined Type on the instance (IFC_EXPORT_PREDEFINEDTYPE), trimmed.</summary>
        public string InstancePredefined { get; set; } = "";
        /// <summary>Type IFC Predefined Type on the type (IFC_EXPORT_PREDEFINEDTYPE_TYPE), trimmed.</summary>
        public string TypePredefined { get; set; } = "";
    }

    /// <summary>The IFC class and CX subtype an element will export as.</summary>
    public sealed class IfcInfo
    {
        public string Entity { get; set; } = "";
        /// <summary>A subtype valid for the entity in the IFC-SG mapping, or null.</summary>
        public string? Subtype { get; set; }
        /// <summary>When no valid subtype was found: the first candidate seen (shown to the user).</summary>
        public string RawSubtype { get; set; } = "";
        public string Source { get; set; } = "";
        public bool Excluded { get; set; }
        public string Category { get; set; } = "";

        public string Label => string.IsNullOrEmpty(Subtype) ? Entity : Entity + "." + Subtype;
    }

    /// <summary>
    /// Port of pyRevit cxfd/ifcclass.py. Order of precedence is the Revit IFC exporter's:
    /// "Export to IFC As" on the instance, then on the type, else the category's default class
    /// (approximate: the export setup's own category table is not read yet).
    /// The CX subtype is the first candidate valid for the entity: ObjectType parameters,
    /// IFC Predefined Type (instance, then type), then the suffix of Export As.
    /// </summary>
    public static class IfcClass
    {
        public static readonly IReadOnlyList<string> ObjectTypeParamNames =
            new[] { "IfcObjectType", "ObjectType", "ObjectTypeOverride", "IfcObjectTypeOverride" };

        public static readonly IReadOnlyDictionary<string, string> CategoryDefaults = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OST_Walls"] = "IfcWall", ["OST_Floors"] = "IfcSlab", ["OST_Roofs"] = "IfcRoof",
            ["OST_Ceilings"] = "IfcCovering", ["OST_Doors"] = "IfcDoor", ["OST_Windows"] = "IfcWindow",
            ["OST_Rooms"] = "IfcSpace", ["OST_Areas"] = "IfcSpace", ["OST_MEPSpaces"] = "IfcSpace",
            ["OST_Stairs"] = "IfcStair", ["OST_StairsRuns"] = "IfcStairFlight", ["OST_StairsLandings"] = "IfcSlab",
            ["OST_StairsSupports"] = "IfcMember", ["OST_StairsRailing"] = "IfcRailing", ["OST_Railings"] = "IfcRailing",
            ["OST_RailingTopRail"] = "IfcRailing", ["OST_RailingHandRail"] = "IfcRailing", ["OST_Ramps"] = "IfcRamp",
            ["OST_Columns"] = "IfcColumn", ["OST_StructuralColumns"] = "IfcColumn", ["OST_StructuralFraming"] = "IfcBeam",
            ["OST_StructuralFoundation"] = "IfcFooting", ["OST_Furniture"] = "IfcFurniture",
            ["OST_FurnitureSystems"] = "IfcFurniture", ["OST_Casework"] = "IfcFurniture",
            ["OST_GenericModel"] = "IfcBuildingElementProxy", ["OST_SpecialityEquipment"] = "IfcBuildingElementProxy",
            ["OST_PlumbingFixtures"] = "IfcSanitaryTerminal", ["OST_PipeCurves"] = "IfcPipeSegment",
            ["OST_FlexPipeCurves"] = "IfcPipeSegment", ["OST_PipeFitting"] = "IfcPipeFitting",
            ["OST_PipeAccessory"] = "IfcValve", ["OST_DuctCurves"] = "IfcDuctSegment",
            ["OST_FlexDuctCurves"] = "IfcDuctSegment", ["OST_DuctFitting"] = "IfcDuctFitting",
            ["OST_DuctTerminal"] = "IfcAirTerminal", ["OST_DuctAccessory"] = "IfcDamper",
            ["OST_MechanicalEquipment"] = "IfcUnitaryEquipment", ["OST_Sprinklers"] = "IfcFireSuppressionTerminal",
            ["OST_FireAlarmDevices"] = "IfcAlarm", ["OST_LightingFixtures"] = "IfcLightFixture",
            ["OST_ElectricalEquipment"] = "IfcElectricDistributionBoard", ["OST_ElectricalFixtures"] = "IfcOutlet",
            ["OST_Topography"] = "IfcGeographicElement", ["OST_Toposolid"] = "IfcGeographicElement",
            ["OST_Planting"] = "IfcGeographicElement", ["OST_Site"] = "IfcBuildingElementProxy",
            ["OST_Parking"] = "IfcBuildingElementProxy", ["OST_Entourage"] = "IfcBuildingElementProxy",
            ["OST_CurtainWallPanels"] = "IfcPlate", ["OST_CurtainWallMullions"] = "IfcMember",
            ["OST_Roads"] = "IfcCivilElement", ["OST_Hardscape"] = "IfcBuildingElementProxy",
            ["OST_StructuralStiffener"] = "IfcMember", ["OST_FireProtection"] = "IfcFireSuppressionTerminal",
            ["OST_SecurityDevices"] = "IfcSensor", ["OST_CommunicationDevices"] = "IfcCommunicationsAppliance",
        };

        /// <summary>Predefined type the Revit exporter writes when nothing is set on the element.</summary>
        public static readonly IReadOnlyDictionary<string, string> CategoryDefaultSubtype = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OST_Doors"] = "DOOR", ["OST_Floors"] = "FLOOR", ["OST_Ceilings"] = "CEILING",
            ["OST_StairsLandings"] = "LANDING", ["OST_Rooms"] = "SPACE", ["OST_MEPSpaces"] = "SPACE", ["OST_Areas"] = "AREA_GFA",
        };

        public static IEnumerable<string> CategoriesForEntity(string entity) =>
            CategoryDefaults.Where(kv => kv.Value == entity).Select(kv => kv.Key);

        /// <summary>"IfcWallType.PARAPET" -> ("IfcWall", "PARAPET"); "" -> ("", "").</summary>
        public static (string Entity, string Predefined) ParseExportAs(string? text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return ("", "");
            string squashed = text.Replace(" ", "").ToLowerInvariant();
            if (squashed == "dontexport" || squashed == "notexported") return ("DontExport", "");
            int dot = text.IndexOf('.');
            string ent = (dot >= 0 ? text.Substring(0, dot) : text).Trim();
            string pre = dot >= 0 ? text.Substring(dot + 1) : "";
            if (ent.EndsWith("Type", StringComparison.Ordinal) && ent.StartsWith("ifc", StringComparison.OrdinalIgnoreCase))
                ent = ent.Substring(0, ent.Length - 4);
            if (ent == "IfcWallStandardCase") ent = "IfcWall";
            return (ent, pre.Trim().ToUpperInvariant());
        }

        /// <summary>True if "Export to IFC" is No on the instance, else on the type (the first Yes/No found decides).</summary>
        public static bool ExportFlagSaysNo(ElementFacts f)
        {
            foreach (string? flag in new[] { f.InstanceExportFlag, f.TypeExportFlag })
            {
                if (flag == null) continue;
                string vs = flag.Trim().ToLowerInvariant();
                if (vs == "no" || vs == "dont export" || vs == "don't export") return true;
                if (vs == "yes") return false;
            }
            return false;
        }

        public static IfcInfo Resolve(ElementFacts f, CxMapping mapping)
        {
            var info = new IfcInfo { Category = f.Category ?? "" };
            string ent, asPre;
            if (f.InstanceExportAs.Length > 0)
            {
                (ent, asPre) = ParseExportAs(f.InstanceExportAs);
                info.Source = "Export to IFC As (instance)";
            }
            else if (f.TypeExportAs.Length > 0)
            {
                (ent, asPre) = ParseExportAs(f.TypeExportAs);
                info.Source = "Export Type to IFC As (type)";
            }
            else
            {
                ent = CategoryDefaults.TryGetValue(info.Category, out string? d) ? d : "";
                asPre = "";
                info.Source = ent.Length > 0 ? "Category default" : "Unknown category";
            }

            if (ent == "DontExport" || ExportFlagSaysNo(f)) info.Excluded = true;
            info.Entity = ent;

            var candidates = new List<string>(f.ObjectTypeValues) { f.InstancePredefined, f.TypePredefined, asPre }
                .Where(c => !string.IsNullOrEmpty(c))
                .Select(c => c.ToUpperInvariant())
                .Where(c => c != "USERDEFINED" && c != "NOTDEFINED")
                .ToList();

            IReadOnlyCollection<string> valid = mapping.Subtypes(ent);
            info.Subtype = candidates.FirstOrDefault(valid.Contains);
            if (info.Subtype == null)
            {
                info.RawSubtype = candidates.Count > 0 ? candidates[0] : "";
                if (info.RawSubtype.Length == 0)
                {
                    if (CategoryDefaultSubtype.TryGetValue(info.Category, out string? def) && valid.Contains(def)
                        && CategoryDefaults.TryGetValue(info.Category, out string? catEnt) && ent == catEnt)
                        info.Subtype = def;
                    else if (valid.Contains("N.A"))
                        info.Subtype = "N.A";
                }
            }
            return info;
        }
    }
}
