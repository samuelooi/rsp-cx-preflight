using System;
using System.Collections.Generic;
using System.Linq;
using CxPreflight.Core.Rules;

namespace CxPreflight.Core.Checks
{
    /// <summary>One full check run on one model file.</summary>
    public sealed class PreflightReport
    {
        public IReadOnlyList<CheckResult> Results { get; set; } = Array.Empty<CheckResult>();
        public ParameterAuditResult? Audit { get; set; }
        /// <summary>The header: stages, fill bar and warnings (K-52).</summary>
        public StageReport Stages { get; set; } = new StageReport();

        public CheckResult? Result(string id) => Results.FirstOrDefault(r => r.Id == id);

        public string Verdict => Stages.Verdict;
    }

    public static class PreflightRun
    {
        /// <summary>
        /// Runs every check (the pyRevit gate's set, plus the parameter audit), then builds the
        /// stages. The checks keep pyRevit's statuses for the parity tests; the stages decide
        /// what blocks, by the knowledge base's rulings.
        /// </summary>
        public static PreflightReport Run(ModelFacts m, Requirements req, ParameterAuditResult? audit,
            IDictionary<string, object?>? exportStandard, VersionRules? versions = null, Project.ProjectPolicy? policy = null)
        {
            CxMapping cfg = req.Mapping;
            var (comp, vals, ag) = PreflightChecks.Scan(m, req);
            CheckResult mapping = PreflightChecks.Mapping(m, cfg);
            CheckResult rooms = PreflightChecks.Rooms(m);
            CheckResult levels = PreflightChecks.LevelsAndCoordinates(m);
            CheckResult guid = PreflightChecks.Guids(m);
            CheckResult export = PreflightChecks.Export(m, cfg);
            CheckResult settings = PreflightChecks.ExportSettings(m, exportStandard);

            var results = new List<CheckResult> { comp, vals, mapping, rooms, levels, guid, export, settings, ag };
            return new PreflightReport
            {
                Results = results,
                Audit = audit,
                Stages = StageBuilder.Build(m, req, audit, results.ToDictionary(r => r.Id, StringComparer.Ordinal), exportStandard, versions, policy ?? Project.ProjectPolicy.None),
            };
        }
    }
}
