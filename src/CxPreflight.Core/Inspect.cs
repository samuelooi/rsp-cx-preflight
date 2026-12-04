using System;
using System.Collections.Generic;
using CxPreflight.Core.Checks;

namespace CxPreflight.Core
{
    /// <summary>One CX value of the inspected element.</summary>
    public sealed class InspectValue
    {
        public string Name { get; set; } = "";
        /// <summary>The value as text ("" when blank or not bound).</summary>
        public string Value { get; set; } = "";
        /// <summary>"filled", "blank" or "unbound" (no such parameter on the element or its type).</summary>
        public string State { get; set; } = "unbound";
        /// <summary>The value lives on the element's type: editing it changes every element of that type.</summary>
        public bool OnType { get; set; }
        public bool ReadOnly { get; set; }
        /// <summary>Accepted values from the mapping; empty when any value of the right type goes.</summary>
        public IReadOnlyList<string> Accepted { get; set; } = Array.Empty<string>();
        /// <summary>What a filled value should look like, when it doesn't ("TRUE or FALSE", "a number in mm").</summary>
        public string? Problem { get; set; }
        public string Agencies { get; set; } = "";
        public string Hint { get; set; } = "";
    }

    /// <summary>What Inspect shows for the selected element.</summary>
    public sealed class InspectResult
    {
        public long ElementId { get; set; }
        public string DocumentTitle { get; set; } = "";
        public string Label { get; set; } = "";
        public string Category { get; set; } = "";
        public string IfcClass { get; set; } = "";
        public string Subtype { get; set; } = "";
        /// <summary>Why the class is what it is, or what's wrong with it.</summary>
        public string ClassNote { get; set; } = "";
        public List<InspectValue> Values { get; } = new List<InspectValue>();
        /// <summary>Shown instead of the values: nothing selected, several selected, run the checks first.</summary>
        public string? Message { get; set; }
        public int SelectedCount { get; set; }
    }

    /// <summary>One family type in the A-04 pick-and-fill table.</summary>
    public sealed class TypeRow
    {
        public long TypeId { get; set; }
        public string Label { get; set; } = "";
        public int Instances { get; set; }
        /// <summary>Parameter name → value text ("" when blank, null when the type doesn't have it).</summary>
        public Dictionary<string, string?> Values { get; } = new Dictionary<string, string?>(StringComparer.Ordinal);
    }

    /// <summary>A type parameter the table can fill.</summary>
    public sealed class TypeColumn
    {
        public string Name { get; set; } = "";
        public IReadOnlyList<string> Accepted { get; set; } = Array.Empty<string>();
        public string Hint { get; set; } = "";
    }

    /// <summary>
    /// A-04: every family type exported as one IFC class and subtype, with its CX type values, so the
    /// user can pick types and fill one value on all of them. Instance values are filled in Inspect.
    /// </summary>
    public sealed class TypeTable
    {
        public string Entity { get; set; } = "";
        public string Subtype { get; set; } = "";
        public List<TypeColumn> Columns { get; } = new List<TypeColumn>();
        public List<TypeRow> Rows { get; } = new List<TypeRow>();
        /// <summary>Required parameters bound as instance: filled per element, not here.</summary>
        public List<string> InstanceParameters { get; } = new List<string>();
        public string? Message { get; set; }
    }

    /// <summary>One cell of the fill-by-type table to write: a type parameter value.</summary>
    public sealed class TypeEdit
    {
        public TypeEdit(long typeId, string parameter, string value)
        {
            TypeId = typeId;
            Parameter = parameter;
            Value = value;
        }

        public long TypeId { get; }
        public string Parameter { get; }
        public string Value { get; }
    }

    /// <summary>A fix or guided action from the Warnings tab or the Next step card.</summary>
    public sealed class FixRequest
    {
        public FixKind Kind { get; set; }
        public string DocumentTitle { get; set; } = "";
        public IReadOnlyList<long> Ids { get; set; } = Array.Empty<long>();
        public Dictionary<string, string> Data { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public string? Url { get; set; }
        /// <summary>For RepairParameters: what to load, extend and switch.</summary>
        public Rules.InjectionPlan? Plan { get; set; }
    }

    public sealed class FixResult
    {
        public bool Changed { get; set; }
        public string Message { get; set; } = "";
        public static FixResult Info(string m) => new FixResult { Message = m };
    }
}
