using System;
using System.Collections.Generic;
using System.Linq;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// What the project file changes in one model's run: the optional parameters (K-46, K-47) and the
    /// blank rules (K-49). Empty when the model isn't in a project.
    /// </summary>
    public sealed class ProjectPolicy
    {
        public static readonly ProjectPolicy None = new ProjectPolicy();

        /// <summary>The project's optional parameters (the master list, K-47).</summary>
        public HashSet<string> Optional { get; } = new HashSet<string>(StringComparer.Ordinal);
        public List<BlankRule> BlankRules { get; } = new List<BlankRule>();
        /// <summary>The optional list stored in the model (K-47), as <see cref="CxProject.OptionalKeyOf"/>; null when the model holds none.</summary>
        public string? ModelOptionalKey { get; set; }
        /// <summary>True when the model is in a project (so the model's copy of the optional list is checked).</summary>
        public bool InProject { get; set; }

        public string ProjectOptionalKey => CxProject.OptionalKeyOf(Optional);
        public bool OptionalOutOfSync => InProject && (ModelOptionalKey ?? "") != ProjectOptionalKey;

        /// <summary>The values the reader must collect for the rules' conditions (CX or Revit parameters).</summary>
        public IEnumerable<string> ConditionNames => BlankRules.Select(r => r.ValueName).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct(StringComparer.Ordinal);

        public static ProjectPolicy From(CxProject p, string? modelOptionalKey)
        {
            var policy = new ProjectPolicy { InProject = true, ModelOptionalKey = modelOptionalKey };
            foreach (OptionalParam o in p.Optional) if (o.Parameter.Length > 0) policy.Optional.Add(o.Parameter);
            policy.BlankRules.AddRange(p.BlankRules);
            return policy;
        }
    }
}

namespace CxPreflight.Core.Project
{
    /// <summary>Rules/mandatory_parameters.json: parameters that can't be optional (K-47) or get a blank rule (K-49).</summary>
    public static class MandatoryParameters
    {
        public static HashSet<string> Load(string rulesDir)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                string path = System.IO.Path.Combine(rulesDir, "mandatory_parameters.json");
                if (System.IO.File.Exists(path))
                    foreach (string n in Json.JsonExt.Strs(Json.JsonExt.Obj(Json.MiniJson.Parse(System.IO.File.ReadAllText(path))), "parameters"))
                        set.Add(n);
            }
            catch (Exception) { }
            return set;
        }
    }
}
