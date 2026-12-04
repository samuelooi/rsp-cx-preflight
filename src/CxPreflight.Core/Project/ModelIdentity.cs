using System;
using System.Collections.Generic;
using System.Linq;

namespace CxPreflight.Core.Project
{
    /// <summary>
    /// Which model is this? Port of CX Radar's js/model-id.js, so a record Preflight writes from the
    /// Revit model matches the record Radar writes from its IFC: the element sketch is the 256
    /// smallest FNV-1a hashes of the IFC GlobalIds. Revit derives the GlobalIds from the elements,
    /// so the same model checked in Revit and in Radar shares nearly all of them.
    /// </summary>
    public static class ModelIdentity
    {
        public const int SketchSize = 256;
        public const double SameAt = 0.35, LikelyAt = 0.12;

        /// <summary>FNV-1a, 32-bit, over UTF-16 code units (JavaScript's charCodeAt).</summary>
        public static uint Hash32(string s)
        {
            uint h = 0x811c9dc5;
            foreach (char c in s)
            {
                h ^= c;
                h = unchecked(h * 0x01000193);
            }
            return h;
        }

        /// <summary>The bottom-k sketch of a set of GlobalIds: the k smallest distinct hashes, ascending.</summary>
        public static List<uint> Sketch(IEnumerable<string?> guids, int k = SketchSize)
        {
            var seen = new HashSet<uint>();
            foreach (string? g in guids)
                if (!string.IsNullOrEmpty(g)) seen.Add(Hash32(g!));
            return seen.OrderBy(h => h).Take(k).ToList();
        }

        /// <summary>Estimated Jaccard similarity from two sketches; null when either is too small to say.</summary>
        public static double? Similarity(IReadOnlyList<uint>? a, IReadOnlyList<uint>? b)
        {
            if (a == null || b == null || a.Count < 16 || b.Count < 16) return null;
            int k = Math.Min(a.Count, b.Count);
            var setA = new HashSet<uint>(a);
            var setB = new HashSet<uint>(b);
            int both = setA.Union(setB).OrderBy(h => h).Take(k).Count(h => setA.Contains(h) && setB.Contains(h));
            return (double)both / k;
        }

        /// <summary>"same", "likely" or "none", as Radar's compareIdentity on sketches.</summary>
        public static string Match(IReadOnlyList<uint>? a, IReadOnlyList<uint>? b)
        {
            double? s = Similarity(a, b);
            return s == null ? "none" : s >= SameAt ? "same" : s >= LikelyAt ? "likely" : "none";
        }
    }
}
