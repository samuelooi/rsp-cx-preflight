using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CxPreflight.Core.Json
{
    /// <summary>
    /// A small JSON reader and writer with no dependencies. Core loads in Revit 2024
    /// (.NET Framework 4.8) as well as 2025-2027, and Revit ships its own copies of
    /// System.Text.Json and Newtonsoft.Json, so a package here could clash with them.
    /// Objects parse to Dictionary&lt;string, object?&gt; (insertion order kept), arrays to
    /// List&lt;object?&gt;, numbers to double, plus string, bool and null.
    /// </summary>
    public static class MiniJson
    {
        public static object? Parse(string text)
        {
            var p = new Parser(text ?? throw new ArgumentNullException(nameof(text)));
            p.SkipWs();
            object? v = p.Value();
            p.SkipWs();
            if (!p.End) throw p.Error("Unexpected text after the JSON value");
            return v;
        }

        public static string Write(object? value, bool indent = false)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, indent, 0);
            return sb.ToString();
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s) => _s = s;

            public bool End => _i >= _s.Length;

            public FormatException Error(string what) => new FormatException(what + " at character " + _i + ".");

            public void SkipWs()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\n' || _s[_i] == '\r' || _s[_i] == '﻿')) _i++;
            }

            public object? Value()
            {
                if (End) throw Error("Unexpected end of JSON");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return Obj();
                    case '[': return Arr();
                    case '"': return Str();
                    case 't': Word("true"); return true;
                    case 'f': Word("false"); return false;
                    case 'n': Word("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return Num();
                        throw Error("Unexpected character '" + c + "'");
                }
            }

            private void Word(string w)
            {
                if (string.CompareOrdinal(_s, _i, w, 0, w.Length) != 0) throw Error("Expected " + w);
                _i += w.Length;
            }

            private Dictionary<string, object?> Obj()
            {
                var d = new Dictionary<string, object?>(StringComparer.Ordinal);
                _i++;
                SkipWs();
                if (!End && _s[_i] == '}') { _i++; return d; }
                while (true)
                {
                    SkipWs();
                    if (End || _s[_i] != '"') throw Error("Expected a property name");
                    string k = Str();
                    SkipWs();
                    if (End || _s[_i] != ':') throw Error("Expected ':'");
                    _i++;
                    SkipWs();
                    d[k] = Value();
                    SkipWs();
                    if (End) throw Error("Unexpected end of object");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == '}') { _i++; return d; }
                    throw Error("Expected ',' or '}'");
                }
            }

            private List<object?> Arr()
            {
                var l = new List<object?>();
                _i++;
                SkipWs();
                if (!End && _s[_i] == ']') { _i++; return l; }
                while (true)
                {
                    SkipWs();
                    l.Add(Value());
                    SkipWs();
                    if (End) throw Error("Unexpected end of array");
                    if (_s[_i] == ',') { _i++; continue; }
                    if (_s[_i] == ']') { _i++; return l; }
                    throw Error("Expected ',' or ']'");
                }
            }

            private string Str()
            {
                _i++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (End) throw Error("Unterminated string");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (End) throw Error("Unterminated escape");
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw Error("Bad \\u escape");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw Error("Bad escape '\\" + e + "'");
                    }
                }
            }

            private double Num()
            {
                int start = _i;
                if (_s[_i] == '-') _i++;
                while (_i < _s.Length && "0123456789.eE+-".IndexOf(_s[_i]) >= 0) _i++;
                string t = _s.Substring(start, _i - start);
                if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) throw Error("Bad number '" + t + "'");
                return v;
            }
        }

        private static void WriteValue(StringBuilder sb, object? v, bool indent, int depth)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case int or long or short or byte or uint or ulong or decimal:
                    sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return;
                case IDictionary dict:
                {
                    sb.Append('{');
                    bool first = true;
                    foreach (DictionaryEntry kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, depth + 1);
                        WriteString(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture) ?? "");
                        sb.Append(indent ? ": " : ":");
                        WriteValue(sb, kv.Value, indent, depth + 1);
                    }
                    if (!first) NewLine(sb, indent, depth);
                    sb.Append('}');
                    return;
                }
                case IEnumerable list:
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (object? item in list)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, depth + 1);
                        WriteValue(sb, item, indent, depth + 1);
                    }
                    if (!first) NewLine(sb, indent, depth);
                    sb.Append(']');
                    return;
                }
                default: WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""); return;
            }
        }

        private static void NewLine(StringBuilder sb, bool indent, int depth)
        {
            if (!indent) return;
            sb.Append('\n').Append(' ', depth * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>Null-tolerant accessors for parsed JSON, mirroring Python's dict.get(...) or default.</summary>
    public static class JsonExt
    {
        public static IDictionary<string, object?>? Obj(this object? o) => o as IDictionary<string, object?>;

        public static object? Get(this IDictionary<string, object?>? d, string key) =>
            d != null && d.TryGetValue(key, out object? v) ? v : null;

        public static string? Str(this IDictionary<string, object?>? d, string key) => d.Get(key) as string;

        /// <summary>Python truthiness for a value: null, "", false, 0, empty list/dict are false.</summary>
        public static bool Truthy(object? v) => v switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            double n => n != 0,
            ICollection c => c.Count > 0,
            _ => true,
        };

        public static bool Flag(this IDictionary<string, object?>? d, string key) => Truthy(d.Get(key));

        public static IReadOnlyList<object?> List(this IDictionary<string, object?>? d, string key) =>
            d.Get(key) as List<object?> ?? (IReadOnlyList<object?>)Array.Empty<object?>();

        public static IEnumerable<IDictionary<string, object?>> Objs(this IDictionary<string, object?>? d, string key)
        {
            foreach (object? o in d.List(key))
                if (o is IDictionary<string, object?> x) yield return x;
        }

        public static IEnumerable<string> Strs(this IDictionary<string, object?>? d, string key)
        {
            foreach (object? o in d.List(key))
                if (o is string s) yield return s;
        }
    }
}
