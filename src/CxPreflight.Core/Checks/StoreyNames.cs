using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CxPreflight.Core.Checks
{
    /// <summary>One building storey whose name isn't the standard one (K-20), with the name to offer (A-09).</summary>
    public sealed class StoreyName
    {
        public long LevelId { get; set; }
        public string Name { get; set; } = "";
        /// <summary>The standard name to offer, or null when the storey number can't be read from the name.</summary>
        public string? Suggested { get; set; }
        public string Reason { get; set; } = "";
    }

    /// <summary>
    /// Storey names (K-19, K-20, A-09). The standard is "&lt;n&gt;&lt;st|nd|rd|th&gt; Storey", optionally with a
    /// block suffix: "1st Storey_BLK6". A non-standard name is a warning, never a blocker. A new name
    /// is offered only when the storey number can be read from the old one; it renames the level only.
    /// </summary>
    public static class StoreyNames
    {
        private static readonly Regex Standard = new Regex(@"^(\d+)(st|nd|rd|th) Storey(_[A-Za-z0-9]+)?$", RegexOptions.CultureInvariant);
        private static readonly Regex Suffix = new Regex(@"\s*_\s*([A-Za-z0-9]+)\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex Ordinal = new Regex(@"^\s*0*(\d{1,3})\s*(ST|ND|RD|TH)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Keyword = new Regex(@"(?:^|[\s_\-])(?:L|LV|LVL|LEVEL|STOREY|STY)\s*[\-_]?\s*0*(\d{1,3})(?:$|[\s_\-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex Bare = new Regex(@"^\s*0*(\d{1,3})\s*$", RegexOptions.CultureInvariant);

        public static bool IsStandard(string name)
        {
            Match m = Standard.Match(name);
            return m.Success && OrdinalOf(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)) == m.Groups[2].Value;
        }

        public static string OrdinalOf(int n)
        {
            int t = n % 100;
            if (t >= 11 && t <= 13) return "th";
            return (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
        }

        /// <summary>The storey number read from a level name ("3rd Storey_BLK6", "L03", "LEVEL 3" → 3), or null.</summary>
        public static int? NumberOf(string name)
        {
            string? s = Suggest(name);
            if (s == null) return null;
            int i = 0;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            return int.Parse(s.Substring(0, i), CultureInfo.InvariantCulture);
        }

        /// <summary>The standard name for a level name, or null when its storey number can't be read.</summary>
        public static string? Suggest(string name)
        {
            string rest = name;
            string suffix = "";
            Match s = Suffix.Match(name);
            if (s.Success && s.Index > 0)
            {
                suffix = "_" + s.Groups[1].Value.ToUpperInvariant();
                rest = name.Substring(0, s.Index);
            }
            Match m = Ordinal.Match(rest);
            if (!m.Success) m = Keyword.Match(rest);
            if (!m.Success) m = Bare.Match(rest);
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (n < 1 || n > 199) return null;
            return n.ToString(CultureInfo.InvariantCulture) + OrdinalOf(n) + " Storey" + suffix;
        }

        /// <summary>Building storeys with non-standard names. Offers are dropped when they would clash with another level's name.</summary>
        public static List<StoreyName> Check(IEnumerable<LevelFact> levels)
        {
            var all = levels.ToList();
            var taken = new HashSet<string>(all.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
            var output = new List<StoreyName>();
            foreach (LevelFact l in all.Where(l => l.IsBuildingStory).OrderBy(l => l.Elevation))
            {
                if (IsStandard(l.Name)) continue;
                string? want = Suggest(l.Name);
                output.Add(new StoreyName
                {
                    LevelId = l.Id,
                    Name = l.Name,
                    Suggested = want,
                    Reason = want != null
                        ? "not the standard storey name"
                        : "not a standard storey name; if this level isn't a storey, untick Building Story",
                });
            }
            // Two levels can't share a name: no offer that clashes with a level kept as it is, or with another offer.
            var offers = output.Where(o => o.Suggested != null).GroupBy(o => o.Suggested!, StringComparer.OrdinalIgnoreCase);
            var renamed = new HashSet<string>(output.Where(o => o.Suggested != null).Select(o => o.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var g in offers)
            {
                bool clash = g.Count() > 1 || (taken.Contains(g.Key) && !renamed.Contains(g.Key));
                if (!clash) continue;
                foreach (StoreyName o in g)
                {
                    o.Suggested = null;
                    o.Reason = "not the standard storey name; the standard name is already used by another level";
                }
            }
            return output;
        }
    }
}
