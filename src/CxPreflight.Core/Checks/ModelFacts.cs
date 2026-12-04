using System;
using System.Collections.Generic;
using CxPreflight.Core.Rules;

namespace CxPreflight.Core.Checks
{
    public enum ParamStorage { None, String, Integer, Double, ElementId }

    /// <summary>A parameter value as revitutil.find_param + param_state see it.</summary>
    public sealed class ParamValue
    {
        public static readonly ParamValue Unbound = new ParamValue { State = "unbound" };

        /// <summary>"unbound" (no such parameter on the element or its type), "blank" or "filled".</summary>
        public string State { get; set; } = "unbound";
        /// <summary>The text pyRevit compares (param_state's second value), when filled.</summary>
        public string? Text { get; set; }
        public ParamStorage Storage { get; set; }
        public bool IsYesNo { get; set; }
        /// <summary>AsDouble (internal units) or AsInteger, for range checks.</summary>
        public double? Number { get; set; }
    }

    /// <summary>One model element that the IFC exporter could write out.</summary>
    public sealed class ElementRecord
    {
        public long Id { get; set; }
        public string UniqueId { get; set; } = "";
        public IfcInfo Info { get; set; } = new IfcInfo();
        /// <summary>Category display name (Python: e.Category.Name).</summary>
        public string CategoryName { get; set; } = "";
        /// <summary>"Family : Type", cached per type as pyRevit does.</summary>
        public string Label { get; set; } = "";
        /// <summary>Level id, or null when the element has none.</summary>
        public long? LevelId { get; set; }
        public bool IsInPlace { get; set; }
        /// <summary>IFC_GUID stored on the element ("" when none).</summary>
        public string IfcGuid { get; set; } = "";
        /// <summary>Visible in the export view; null when no export view was checked.</summary>
        public bool? VisibleInExportView { get; set; }
        /// <summary>Why it is not visible, when it is not (pyRevit checks._diagnose).</summary>
        public string? HiddenReason { get; set; }
        /// <summary>
        /// When <see cref="HiddenReason"/> is pyRevit's catch-all (section box, crop or filter): which of
        /// them it is, or that Revit doesn't draw it in 3D views. Not in the parity output.
        /// </summary>
        public string? HiddenDetail { get; set; }
        /// <summary>Values of the parameters it must carry, keyed by the exact required name.</summary>
        public Dictionary<string, ParamValue> Values { get; } = new Dictionary<string, ParamValue>(StringComparer.Ordinal);
        /// <summary>K-49: the values blank rules depend on (CX or Revit parameters not in <see cref="Values"/>), as text.</summary>
        public Dictionary<string, string> Extra { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>The IFC GlobalId the element exports with (stored IfcGUID, else derived from the element), for the model identity.</summary>
        public string ExportGuid { get; set; } = "";
    }

    public sealed class LevelFact
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        /// <summary>Elevation in internal units (sort key, as pyRevit).</summary>
        public double Elevation { get; set; }
        public double ProjectElevationMm { get; set; }
        public bool IsBuildingStory { get; set; }
        /// <summary>The IfcBuildingStorey GlobalId (stored IfcGUID, else derived), for the model identity.</summary>
        public string Guid { get; set; } = "";
    }

    public sealed class SpatialFact
    {
        public long Id { get; set; }
        public bool Placed { get; set; }
        /// <summary>Area in internal units; &lt;= 0 means not enclosed.</summary>
        public double Area { get; set; }
        public string Name { get; set; } = "";
        public string Number { get; set; } = "";
        public long LevelId { get; set; }
        /// <summary>Area scheme name, for areas.</summary>
        public string Scheme { get; set; } = "";
    }

    /// <summary>Everything the checks read from one model.</summary>
    public sealed class ModelFacts
    {
        public string Title { get; set; } = "";
        /// <summary>revitutil.collect_model_elements: what the gate and the checks index.</summary>
        public List<ElementRecord> Elements { get; } = new List<ElementRecord>();
        public List<LevelFact> Levels { get; } = new List<LevelFact>();
        public List<SpatialFact> Rooms { get; } = new List<SpatialFact>();
        public List<SpatialFact> Areas { get; } = new List<SpatialFact>();
        /// <summary>IFC_TYPE_GUID of every element type that has one: (type id, guid).</summary>
        public List<(long Id, string Guid)> TypeGuids { get; } = new List<(long, string)>();

        // Coordinates, in metres / degrees.
        public double BasePointE { get; set; }
        public double BasePointN { get; set; }
        public double BasePointZ { get; set; }
        public double AngleToTrueNorth { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public string PlaceName { get; set; } = "";
        public int LinkInstances { get; set; }

        /// <summary>The name the export view must have (RSP standard): a 3D view called "IFC".</summary>
        public const string RequiredExportView = "IFC";

        /// <summary>The 3D view named "IFC" that the export check used, or null when the model has none.</summary>
        public string? ExportViewName { get; set; }

        /// <summary>When there is no "IFC" 3D view: other views that look meant for export (3D views with "ifc" in the name, or a non-3D view named IFC).</summary>
        public List<string> ExportViewCandidates { get; } = new List<string>();

        /// <summary>Saved IFC export setups: name -> settings (strings, or parsed JSON values).</summary>
        public Dictionary<string, IDictionary<string, object?>> ExportSetups { get; } = new Dictionary<string, IDictionary<string, object?>>(StringComparer.Ordinal);
        public List<string> UnreadableExportSchemas { get; } = new List<string>();

        /// <summary>
        /// The project log's "not required" marks: element UniqueId -> parameter names. Kept for the
        /// pyRevit parity checks only; the stages and the fill bar ignore them (K-54).
        /// </summary>
        public Dictionary<string, HashSet<string>> NotRequired { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        /// <summary>Revit's version number ("2025") and build, as the application reports them.</summary>
        public string RevitVersion { get; set; } = "";
        public string RevitBuild { get; set; } = "";
        /// <summary>FileVersion of the IFC exporter Revit uses (e.g. "25.4.50.6"); null when it couldn't be read.</summary>
        public string? ExporterVersion { get; set; }
        /// <summary>Where <see cref="ExporterVersion"/> was read from, for the detail line.</summary>
        public string ExporterSource { get; set; } = "";

        /// <summary>Building-storey levels the stages check by name (K-20).</summary>
        public IEnumerable<LevelFact> Storeys => Levels.FindAll(l => l.IsBuildingStory);

        /// <summary>CX instance parameters bound without "vary by group instance" (K-22): their names.</summary>
        public List<string> NotVaryingByGroup { get; } = new List<string>();

        /// <summary>IfcProject, IfcSite and IfcBuilding GlobalIds stored on Project Information by the last export ("" when none).</summary>
        public string ProjectGuid { get; set; } = "";
        public string SiteGuid { get; set; } = "";
        public string BuildingGuid { get; set; } = "";
        /// <summary>The full path of the model (or its central model), for the project record.</summary>
        public string PathName { get; set; } = "";
    }
}
