using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CxPreflight.Core.Checks;

namespace CxPreflight.Core.Project
{
    /// <summary>One file of the project as the Setup tab's project card shows it.</summary>
    public sealed class FileStatus
    {
        public ProjectFile File { get; set; } = new ProjectFile();
        public ModelRecord? Record { get; set; }
        public double Weight { get; set; }
        /// <summary>No record, or the last check is older than <see cref="ProjectReadiness.StaleAfterDays"/>.</summary>
        public bool Stale { get; set; }
    }

    /// <summary>A finding that needs more than one file (HANDOVER §4: the project card).</summary>
    public sealed class CrossFileIssue
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Detail { get; set; } = "";
        public string More { get; set; } = "";
    }

    /// <summary>
    /// Project readiness (decision 7): each exported file's readiness % weighted by its exported
    /// elements, or by the BIM Lead's weight; plus the cross-file checks: storeys against the datum
    /// file (K-40), IfcGUIDs shared between files (copies, decision 10), files not checked lately,
    /// and files checked with another COP edition than the project's (K-04). Coordinates are not
    /// compared with the datum file (A-10).
    /// </summary>
    public sealed class ProjectReadiness
    {
        public const int StaleAfterDays = 7;
        /// <summary>A storey this far (mm) from the datum's level of the same ordinal is flagged.</summary>
        public const double LevelToleranceMm = 1.0;

        public List<FileStatus> Files { get; } = new List<FileStatus>();
        public List<CrossFileIssue> Issues { get; } = new List<CrossFileIssue>();
        /// <summary>Null until at least one exported file has a record.</summary>
        public int? Percent { get; set; }
        public int Exported => Files.Count(f => f.File.Role == FileRoles.Exported);
        public int Checked => Files.Count(f => f.File.Role == FileRoles.Exported && f.Record != null);

        public string Summary => Percent == null
            ? $"{Exported} exported files · none checked yet"
            : $"Project {Percent}% · {Checked} of {Exported} exported files checked";

        public static ProjectReadiness Build(CxProject p, IReadOnlyList<ModelRecord> records, Func<string, HashSet<string>> guidsOf, DateTime now)
        {
            var pr = new ProjectReadiness();
            var byId = records.GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
            foreach (ProjectFile f in p.ActiveFiles)
            {
                byId.TryGetValue(f.Id, out ModelRecord? rec);
                DateTime? at = rec?.CheckedTime;
                pr.Files.Add(new FileStatus
                {
                    File = f,
                    Record = rec,
                    Weight = f.Weight ?? rec?.Exported ?? 0,
                    Stale = f.Kind == "revit" && (rec == null || at == null || (now - at.Value).TotalDays > StaleAfterDays),
                });
            }

            var scored = pr.Files.Where(s => s.File.Role == FileRoles.Exported && s.Record != null).ToList();
            double w = scored.Sum(s => s.Weight);
            if (scored.Count > 0)
                pr.Percent = (int)Math.Round(w > 0 ? scored.Sum(s => s.Weight * s.Record!.Percent) / w : scored.Average(s => s.Record!.Percent), MidpointRounding.AwayFromZero);

            Storeys(pr);
            DuplicateGuids(pr, guidsOf);
            var old = pr.Files.Where(s => s.File.Role == FileRoles.Exported && s.File.Kind == "revit" && s.Stale).ToList();
            if (old.Count > 0)
                pr.Issues.Add(new CrossFileIssue
                {
                    Id = "not_checked", Name = "Files not checked lately",
                    Detail = $"{old.Count} exported files",
                    More = string.Join("\n", old.Select(s => s.File.Name + ": " + (s.Record == null ? "never checked" : "last checked " + s.Record.CheckedAt.Substring(0, Math.Min(10, s.Record.CheckedAt.Length))))),
                });
            if (p.Edition.Length > 0)
            {
                var other = scored.Where(s => s.Record!.Edition.Length > 0 && s.Record.Edition != p.Edition).ToList();
                if (other.Count > 0)
                    pr.Issues.Add(new CrossFileIssue
                    {
                        Id = "edition", Name = "Checked with another COP edition",
                        Detail = $"{other.Count} files (the project is COP {p.Edition})",
                        More = string.Join("\n", other.Select(s => $"{s.File.Name}: COP {s.Record!.Edition}")),
                    });
            }
            return pr;
        }

        /// <summary>K-40: each exported file's storeys against the datum file's levels, matched by storey number.</summary>
        private static void Storeys(ProjectReadiness pr)
        {
            FileStatus? datum = pr.Files.FirstOrDefault(s => s.File.Role == FileRoles.Datum && s.Record != null);
            if (datum == null) return;
            var master = new Dictionary<int, (string Name, double Mm)>();
            foreach (var l in datum.Record!.Levels)
                if (StoreyNames.NumberOf(l.Name) is int n && !master.ContainsKey(n)) master[n] = (l.Name, l.ElevationMm);
            if (master.Count == 0) return;
            var lines = new List<string>();
            foreach (FileStatus s in pr.Files.Where(s => s.File.Role == FileRoles.Exported && s.Record != null))
                foreach (var l in s.Record!.Levels.Where(l => l.Storey))
                {
                    if (!(StoreyNames.NumberOf(l.Name) is int n)) continue;
                    if (!master.TryGetValue(n, out var d)) lines.Add($"{s.File.Name}: {l.Name} isn't in the datum file");
                    else if (Math.Abs(d.Mm - l.ElevationMm) > LevelToleranceMm)
                        lines.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1} at {2:+0.000;-0.000} m, datum {3:+0.000;-0.000} m",
                            s.File.Name, l.Name, l.ElevationMm / 1000, d.Mm / 1000));
                }
            if (lines.Count > 0)
                pr.Issues.Add(new CrossFileIssue
                {
                    Id = "storeys_datum", Name = "Storeys differ from the datum file",
                    Detail = $"{lines.Count} storeys",
                    More = string.Join("\n", lines.Take(20)) + (lines.Count > 20 ? $"\n… {lines.Count - 20} more" : ""),
                });
        }

        /// <summary>IfcGUIDs that two exported files share: elements copied between files instead of split with Save As (decision 10).</summary>
        private static void DuplicateGuids(ProjectReadiness pr, Func<string, HashSet<string>> guidsOf)
        {
            var files = pr.Files.Where(s => s.File.Role == FileRoles.Exported && s.Record != null).ToList();
            if (files.Count < 2) return;
            var sets = files.Select(s => (s.File.Name, Guids: guidsOf(s.File.Id))).Where(x => x.Guids.Count > 0).ToList();
            var lines = new List<string>();
            int total = 0;
            for (int i = 0; i < sets.Count; i++)
                for (int j = i + 1; j < sets.Count; j++)
                {
                    int n = sets[i].Guids.Count(sets[j].Guids.Contains);
                    if (n == 0) continue;
                    total += n;
                    lines.Add($"{sets[i].Name} and {sets[j].Name}: {n:N0}");
                }
            if (total > 0)
                pr.Issues.Add(new CrossFileIssue
                {
                    Id = "guids_across", Name = "IfcGUIDs shared between files",
                    Detail = $"{total:N0} elements",
                    More = "Usually elements copied between files instead of split with Save As. The copies need their own IfcGUIDs.\n" + string.Join("\n", lines),
                });
        }
    }
}
