using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Emby.SubFinder.Core
{
    /// <summary>
    /// A value read from JSON, for the OpenSubtitles replies: asking for something that isn't there gives an empty value
    /// rather than an error, so a reply with a field missing or of another type still reads.
    /// </summary>
    public sealed class Json
    {
        public static readonly Json Missing = new Json(null, false);

        private readonly object _value;

        private Json(object value, bool exists)
        {
            _value = value;
            Exists = exists;
        }

        /// <summary>False for a name or position that wasn't in the reply (a JSON null does exist).</summary>
        public bool Exists { get; }

        public bool IsNull => _value == null;

        public Json this[string name] =>
            _value is Dictionary<string, object> map && map.TryGetValue(name, out var v) ? new Json(v, true) : Missing;

        public Json this[int index] =>
            _value is List<object> list && index >= 0 && index < list.Count ? new Json(list[index], true) : Missing;

        public IEnumerable<Json> Items =>
            _value is List<object> list ? list.Select(v => new Json(v, true)) : Enumerable.Empty<Json>();

        /// <summary>Text as it is; a number or true/false as its text; null for anything else.</summary>
        public string Text
        {
            get
            {
                if (_value is string s) return s;
                if (_value is double d) return d.ToString("R", CultureInfo.InvariantCulture);
                if (_value is bool b) return b ? "true" : "false";
                return null;
            }
        }

        /// <summary>A number, also when it was sent as text ("23.976").</summary>
        public double? Number
        {
            get
            {
                if (_value is double d) return d;
                if (_value is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                return null;
            }
        }

        public long? Whole
        {
            get
            {
                var n = Number;
                return n.HasValue && !double.IsNaN(n.Value) && !double.IsInfinity(n.Value) ? (long?)Math.Round(n.Value) : null;
            }
        }

        /// <summary>true/false, also as 1/0 or text.</summary>
        public bool Flag
        {
            get
            {
                if (_value is bool b) return b;
                if (_value is double d) return d != 0;
                if (_value is string s) return s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase);
                return false;
            }
        }

        /// <exception cref="FormatException">The text isn't JSON.</exception>
        public static Json Parse(string text)
        {
            var reader = new Reader(text ?? string.Empty);
            var value = reader.Value();
            reader.SkipSpace();
            if (!reader.AtEnd) throw new FormatException("Text after the end of the JSON value at position " + reader.Position);
            return new Json(value, true);
        }

        /// <summary>The reply as JSON, or <see cref="Missing"/> when it isn't (an HTML error page, an empty body).</summary>
        public static Json ParseOrMissing(string text)
        {
            try { return Parse(text); }
            catch (FormatException) { return Missing; }
        }

        /// <summary>A JSON object from names and values (text, whole numbers and true/false).</summary>
        public static string Write(params (string Name, object Value)[] fields)
        {
            var sb = new StringBuilder("{");
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0) sb.Append(',');
                AppendString(sb, fields[i].Name);
                sb.Append(':');
                var v = fields[i].Value;
                if (v == null) sb.Append("null");
                else if (v is bool b) sb.Append(b ? "true" : "false");
                else if (v is int || v is long) sb.Append(Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                else AppendString(sb, v.ToString());
            }
            return sb.Append('}').ToString();
        }

        private static void AppendString(StringBuilder sb, string text)
        {
            sb.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Reader
        {
            private readonly string _text;
            private int _at;
            private int _depth;

            public Reader(string text)
            {
                _text = text;
            }

            public bool AtEnd => _at >= _text.Length;
            public int Position => _at;

            public void SkipSpace()
            {
                while (_at < _text.Length && (_text[_at] == ' ' || _text[_at] == '\t' || _text[_at] == '\r' || _text[_at] == '\n' || _text[_at] == '﻿')) _at++;
            }

            public object Value()
            {
                SkipSpace();
                if (AtEnd) throw new FormatException("The JSON ends early");
                // Nothing a provider sends is this deep; a reply that is can't be trusted.
                if (_depth > 64) throw new FormatException("The JSON is nested too deep");
                var c = _text[_at];
                if (c == '{') return Object();
                if (c == '[') return Array();
                if (c == '"') return String();
                if (Word("true")) return true;
                if (Word("false")) return false;
                if (Word("null")) return null;
                return Number();
            }

            private bool Word(string word)
            {
                if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0) return false;
                _at += word.Length;
                return true;
            }

            private Dictionary<string, object> Object()
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                _at++;
                _depth++;
                SkipSpace();
                if (Take('}')) { _depth--; return map; }
                while (true)
                {
                    SkipSpace();
                    if (AtEnd || _text[_at] != '"') throw new FormatException("A name was expected at position " + _at);
                    var name = String();
                    SkipSpace();
                    if (!Take(':')) throw new FormatException("':' was expected at position " + _at);
                    map[name] = Value();
                    SkipSpace();
                    if (Take(',')) continue;
                    if (Take('}')) { _depth--; return map; }
                    throw new FormatException("',' or '}' was expected at position " + _at);
                }
            }

            private List<object> Array()
            {
                var list = new List<object>();
                _at++;
                _depth++;
                SkipSpace();
                if (Take(']')) { _depth--; return list; }
                while (true)
                {
                    list.Add(Value());
                    SkipSpace();
                    if (Take(',')) continue;
                    if (Take(']')) { _depth--; return list; }
                    throw new FormatException("',' or ']' was expected at position " + _at);
                }
            }

            private bool Take(char c)
            {
                if (AtEnd || _text[_at] != c) return false;
                _at++;
                return true;
            }

            private string String()
            {
                var sb = new StringBuilder();
                _at++;
                while (true)
                {
                    if (AtEnd) throw new FormatException("A text value never ends");
                    var c = _text[_at++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (AtEnd) throw new FormatException("A text value never ends");
                    var e = _text[_at++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (_at + 4 > _text.Length || !int.TryParse(_text.Substring(_at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                throw new FormatException("A bad \\u escape at position " + _at);
                            sb.Append((char)code);
                            _at += 4;
                            break;
                        default: sb.Append(e); break;   // \" \\ \/
                    }
                }
            }

            private object Number()
            {
                var start = _at;
                while (_at < _text.Length && "+-0123456789.eE".IndexOf(_text[_at]) >= 0) _at++;
                if (_at == start || !double.TryParse(_text.Substring(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    throw new FormatException("Not JSON at position " + start);
                return number;
            }
        }
    }
}
