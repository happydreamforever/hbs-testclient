using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Hbs.Core.WebApi
{
    /// <summary>
    /// Minimal JSON parser/serializer so the net48 client needs zero NuGet
    /// dependencies. Parse produces Dictionary&lt;string,object&gt; / List&lt;object&gt; /
    /// string / long / double / bool / null. Serialize accepts the same shapes.
    /// </summary>
    public static class MiniJson
    {
        public static object Parse(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException("text");
            }
            Parser p = new Parser(text);
            object value = p.ParseValue();
            p.SkipWhitespace();
            if (!p.AtEnd)
            {
                throw new FormatException("Trailing characters at offset " + p.Position + ": " + p.RestPreview());
            }
            return value;
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            object parsed = Parse(text);
            Dictionary<string, object> obj = parsed as Dictionary<string, object>;
            if (obj == null)
            {
                throw new FormatException("Expected a JSON object, got " + TypeName(parsed));
            }
            return obj;
        }

        public static string Serialize(object value)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, value);
            return sb.ToString();
        }

        public static string GetString(Dictionary<string, object> obj, string key, string fallback = null)
        {
            object v;
            if (obj != null && obj.TryGetValue(key, out v))
            {
                if (v == null)
                {
                    return fallback;
                }
                if (v is string)
                {
                    return (string)v;
                }
                return Serialize(v);
            }
            return fallback;
        }

        public static long GetLong(Dictionary<string, object> obj, string key, long fallback = 0)
        {
            object v;
            if (obj != null && obj.TryGetValue(key, out v) && v != null)
            {
                if (v is long)
                {
                    return (long)v;
                }
                if (v is double)
                {
                    return (long)(double)v;
                }
                long parsed;
                if (long.TryParse(v as string, out parsed))
                {
                    return parsed;
                }
            }
            return fallback;
        }

        private static string TypeName(object o)
        {
            if (o == null)
            {
                return "null";
            }
            if (o is Dictionary<string, object>)
            {
                return "object";
            }
            if (o is List<object>)
            {
                return "array";
            }
            return o.GetType().Name;
        }

        // ------------------------------------------------------------------ parser

        private sealed class Parser
        {
            private readonly string _text;
            private int _pos;

            public Parser(string text)
            {
                _text = text;
            }

            public bool AtEnd
            {
                get { return _pos >= _text.Length; }
            }

            public int Position
            {
                get { return _pos; }
            }

            public string RestPreview()
            {
                int len = Math.Min(20, _text.Length - _pos);
                return _text.Substring(_pos, len);
            }

            public void SkipWhitespace()
            {
                while (_pos < _text.Length && " \t\r\n".IndexOf(_text[_pos]) >= 0)
                {
                    _pos++;
                }
            }

            private char Peek()
            {
                if (_pos >= _text.Length)
                {
                    throw new FormatException("Unexpected end of JSON");
                }
                return _text[_pos];
            }

            private void Expect(char c)
            {
                if (_pos >= _text.Length || _text[_pos] != c)
                {
                    throw new FormatException("Expected '" + c + "' at offset " + _pos);
                }
                _pos++;
            }

            public object ParseValue()
            {
                SkipWhitespace();
                char c = Peek();
                switch (c)
                {
                    case '{':
                        return ParseObject();
                    case '[':
                        return ParseArray();
                    case '"':
                        return ParseString();
                    case 't':
                        ExpectWord("true");
                        return true;
                    case 'f':
                        ExpectWord("false");
                        return false;
                    case 'n':
                        ExpectWord("null");
                        return null;
                    default:
                        return ParseNumber();
                }
            }

            private void ExpectWord(string word)
            {
                if (_pos + word.Length > _text.Length || string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0)
                {
                    throw new FormatException("Invalid token at offset " + _pos);
                }
                _pos += word.Length;
            }

            private Dictionary<string, object> ParseObject()
            {
                Expect('{');
                Dictionary<string, object> result = new Dictionary<string, object>();
                SkipWhitespace();
                if (!AtEnd && Peek() == '}')
                {
                    _pos++;
                    return result;
                }
                while (true)
                {
                    SkipWhitespace();
                    string key = ParseString();
                    SkipWhitespace();
                    Expect(':');
                    result[key] = ParseValue();
                    SkipWhitespace();
                    char c = Peek();
                    if (c == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (c == '}')
                    {
                        _pos++;
                        return result;
                    }
                    throw new FormatException("Expected ',' or '}' at offset " + _pos);
                }
            }

            private List<object> ParseArray()
            {
                Expect('[');
                List<object> result = new List<object>();
                SkipWhitespace();
                if (!AtEnd && Peek() == ']')
                {
                    _pos++;
                    return result;
                }
                while (true)
                {
                    result.Add(ParseValue());
                    SkipWhitespace();
                    char c = Peek();
                    if (c == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (c == ']')
                    {
                        _pos++;
                        return result;
                    }
                    throw new FormatException("Expected ',' or ']' at offset " + _pos);
                }
            }

            private string ParseString()
            {
                Expect('"');
                StringBuilder sb = new StringBuilder();
                while (true)
                {
                    if (_pos >= _text.Length)
                    {
                        throw new FormatException("Unterminated string");
                    }
                    char c = _text[_pos++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }
                    if (c == '\\')
                    {
                        if (_pos >= _text.Length)
                        {
                            throw new FormatException("Unterminated escape");
                        }
                        char e = _text[_pos++];
                        switch (e)
                        {
                            case '"':
                                sb.Append('"');
                                break;
                            case '\\':
                                sb.Append('\\');
                                break;
                            case '/':
                                sb.Append('/');
                                break;
                            case 'b':
                                sb.Append('\b');
                                break;
                            case 'f':
                                sb.Append('\f');
                                break;
                            case 'n':
                                sb.Append('\n');
                                break;
                            case 'r':
                                sb.Append('\r');
                                break;
                            case 't':
                                sb.Append('\t');
                                break;
                            case 'u':
                            {
                                if (_pos + 4 > _text.Length)
                                {
                                    throw new FormatException("Bad \\u escape at offset " + _pos);
                                }
                                int code = int.Parse(_text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                                _pos += 4;
                                sb.Append((char)code);
                                break;
                            }
                            default:
                                throw new FormatException("Unknown escape \\" + e);
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            private object ParseNumber()
            {
                int start = _pos;
                while (_pos < _text.Length && "0123456789+-.eE".IndexOf(_text[_pos]) >= 0)
                {
                    _pos++;
                }
                if (_pos == start)
                {
                    throw new FormatException("Invalid value at offset " + start);
                }
                string token = _text.Substring(start, _pos - start);
                long asLong;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out asLong))
                {
                    return asLong;
                }
                double asDouble;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out asDouble))
                {
                    return asDouble;
                }
                throw new FormatException("Invalid number: " + token);
            }
        }

        // ------------------------------------------------------------------ writer

        private static void WriteValue(StringBuilder sb, object value)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            if (value is string)
            {
                WriteString(sb, (string)value);
                return;
            }
            if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is long || value is int || value is short || value is byte || value is uint || value is ulong)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is double)
            {
                sb.Append(((double)value).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (value is float)
            {
                sb.Append(((float)value).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            IDictionary<string, object> dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, object> kv in dict)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(':');
                    WriteValue(sb, kv.Value);
                }
                sb.Append('}');
                return;
            }
            System.Collections.IEnumerable enumerable = value as System.Collections.IEnumerable;
            if (enumerable != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in enumerable)
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }
            throw new ArgumentException("Cannot serialize " + value.GetType().Name);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"':
                        sb.Append("\\\"");
                        break;
                    case '\\':
                        sb.Append("\\\\");
                        break;
                    case '\b':
                        sb.Append("\\b");
                        break;
                    case '\f':
                        sb.Append("\\f");
                        break;
                    case '\n':
                        sb.Append("\\n");
                        break;
                    case '\r':
                        sb.Append("\\r");
                        break;
                    case '\t':
                        sb.Append("\\t");
                        break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4"));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
