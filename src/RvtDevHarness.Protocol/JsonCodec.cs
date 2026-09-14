using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RvtDevHarness.Protocol
{
    /// <summary>
    /// Minimal, dependency-free JSON codec. Object model: Dictionary&lt;string, object?&gt; for
    /// objects, List&lt;object?&gt; for arrays, string, long, double, bool, and null for scalars.
    /// Hand-rolled because Revit preloads JSON libraries that conflict with
    /// System.Text.Json/Newtonsoft when loaded from a manifest-loaded add-in.
    /// </summary>
    public static class JsonCodec
    {
        /// <summary>
        /// Hard cap on how deeply arrays and objects may nest before <see cref="Parse"/> refuses the
        /// document. The reader is recursive, so without this an attacker-shaped body of nothing but
        /// open brackets exhausts the stack: a <c>StackOverflowException</c> is uncatchable on .NET and
        /// kills the whole process — in this codebase, the human's Revit session, since the same parser
        /// runs on the UI render thread (<c>PreviewOverlayStyle</c>) and on the HTTP transport thread
        /// (<c>PipeRequest.Parse</c>). Exceeding the cap is an ordinary <see cref="FormatException"/>,
        /// which every call site already degrades on. 64 is far deeper than any harness payload:
        /// requests and preview change sets are a handful of levels at most.
        /// </summary>
        public const int MaxDepth = 64;

        public static object? Parse(string json)
        {
            if (json is null) throw new ArgumentNullException(nameof(json));

            var reader = new JsonReader(json);
            reader.SkipWhitespace();
            var value = reader.ReadValue();
            reader.SkipWhitespace();
            if (!reader.AtEnd)
            {
                throw new FormatException($"Unexpected trailing content at position {reader.Position}.");
            }
            return value;
        }

        public static string Serialize(object? value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object? value)
        {
            switch (value)
            {
                case null:
                    sb.Append("null");
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case string s:
                    WriteString(sb, s);
                    break;
                case long l:
                    sb.Append(l.ToString(CultureInfo.InvariantCulture));
                    break;
                case int i:
                    sb.Append(i.ToString(CultureInfo.InvariantCulture));
                    break;
                case double d:
                    WriteDouble(sb, d);
                    break;
                case float f:
                    WriteDouble(sb, f);
                    break;
                case IDictionary<string, object?> obj:
                    WriteObject(sb, obj);
                    break;
                case System.Collections.IEnumerable enumerable:
                    WriteArray(sb, enumerable);
                    break;
                default:
                    throw new FormatException($"Cannot serialize value of type {value.GetType()}.");
            }
        }

        private static void WriteDouble(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                throw new FormatException("Cannot serialize NaN or Infinity as JSON.");
            }
            var text = d.ToString("R", CultureInfo.InvariantCulture);
            sb.Append(text);
        }

        private static void WriteObject(StringBuilder sb, IDictionary<string, object?> obj)
        {
            sb.Append('{');
            var first = true;
            foreach (var kvp in obj)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteString(sb, kvp.Key);
                sb.Append(':');
                WriteValue(sb, kvp.Value);
            }
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, System.Collections.IEnumerable array)
        {
            sb.Append('[');
            var first = true;
            foreach (var item in array)
            {
                if (!first) sb.Append(',');
                first = false;
                WriteValue(sb, item);
            }
            sb.Append(']');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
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
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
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

        private sealed class JsonReader
        {
            private readonly string _s;
            private int _pos;
            private int _depth;

            public JsonReader(string s)
            {
                _s = s;
                _pos = 0;
                _depth = 0;
            }

            public int Position => _pos;
            public bool AtEnd => _pos >= _s.Length;

            private char Current
            {
                get
                {
                    if (_pos >= _s.Length)
                    {
                        throw new FormatException($"Unexpected end of input at position {_pos}.");
                    }
                    return _s[_pos];
                }
            }

            public void SkipWhitespace()
            {
                while (_pos < _s.Length)
                {
                    var c = _s[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    {
                        _pos++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public object? ReadValue()
            {
                SkipWhitespace();
                if (AtEnd)
                {
                    throw new FormatException($"Unexpected end of input at position {_pos}.");
                }

                var c = Current;
                switch (c)
                {
                    case '{':
                        EnterContainer();
                        var obj = ReadObject();
                        _depth--;
                        return obj;
                    case '[':
                        EnterContainer();
                        var array = ReadArray();
                        _depth--;
                        return array;
                    case '"':
                        return ReadString();
                    case 't':
                        return ReadLiteral("true", true);
                    case 'f':
                        return ReadLiteral("false", false);
                    case 'n':
                        return ReadLiteral("null", null);
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumber();
                        }
                        throw new FormatException($"Unexpected character '{c}' at position {_pos}.");
                }
            }

            /// <summary>
            /// Counts one level of array/object nesting, refusing the document past
            /// <see cref="MaxDepth"/>. Called from the single point where a container is entered
            /// (<see cref="ReadValue"/>), which decrements again once the container is closed; the throw
            /// path does not bother to unwind because the reader is single-use and the exception
            /// abandons the whole parse.
            /// </summary>
            private void EnterContainer()
            {
                _depth++;
                if (_depth > MaxDepth)
                {
                    throw new FormatException($"JSON nesting deeper than {MaxDepth} at position {_pos}.");
                }
            }

            private object? ReadLiteral(string literal, object? value)
            {
                if (_pos + literal.Length > _s.Length || string.CompareOrdinal(_s, _pos, literal, 0, literal.Length) != 0)
                {
                    throw new FormatException($"Invalid literal at position {_pos}.");
                }
                _pos += literal.Length;
                return value;
            }

            private Dictionary<string, object?> ReadObject()
            {
                var result = new Dictionary<string, object?>();
                Expect('{');
                SkipWhitespace();
                if (!AtEnd && Current == '}')
                {
                    _pos++;
                    return result;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || Current != '"')
                    {
                        throw new FormatException($"Expected string key at position {_pos}.");
                    }
                    var key = ReadString();
                    SkipWhitespace();
                    Expect(':');
                    var value = ReadValue();
                    result[key] = value;
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new FormatException($"Unterminated object at position {_pos}.");
                    }
                    if (Current == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (Current == '}')
                    {
                        _pos++;
                        break;
                    }
                    throw new FormatException($"Expected ',' or '}}' at position {_pos}.");
                }
                return result;
            }

            private List<object?> ReadArray()
            {
                var result = new List<object?>();
                Expect('[');
                SkipWhitespace();
                if (!AtEnd && Current == ']')
                {
                    _pos++;
                    return result;
                }

                while (true)
                {
                    var value = ReadValue();
                    result.Add(value);
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new FormatException($"Unterminated array at position {_pos}.");
                    }
                    if (Current == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (Current == ']')
                    {
                        _pos++;
                        break;
                    }
                    throw new FormatException($"Expected ',' or ']' at position {_pos}.");
                }
                return result;
            }

            private string ReadString()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd)
                    {
                        throw new FormatException($"Unterminated string at position {_pos}.");
                    }
                    var c = _s[_pos++];
                    if (c == '"')
                    {
                        break;
                    }
                    if (c == '\\')
                    {
                        if (AtEnd)
                        {
                            throw new FormatException($"Unterminated escape sequence at position {_pos}.");
                        }
                        var esc = _s[_pos++];
                        switch (esc)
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
                                sb.Append(ReadUnicodeEscape());
                                break;
                            default:
                                throw new FormatException($"Invalid escape sequence '\\{esc}' at position {_pos - 1}.");
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new FormatException($"Unescaped control character at position {_pos - 1}.");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private char ReadUnicodeEscape()
            {
                if (_pos + 4 > _s.Length)
                {
                    throw new FormatException($"Invalid unicode escape at position {_pos}.");
                }
                var hex = _s.Substring(_pos, 4);
                if (!ushort.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                {
                    throw new FormatException($"Invalid unicode escape '\\u{hex}' at position {_pos}.");
                }
                _pos += 4;
                return (char)code;
            }

            private object ReadNumber()
            {
                var start = _pos;
                var isDouble = false;

                if (!AtEnd && Current == '-')
                {
                    _pos++;
                }

                if (AtEnd || !IsDigit(Current))
                {
                    throw new FormatException($"Invalid number at position {start}.");
                }

                if (Current == '0')
                {
                    _pos++;
                }
                else
                {
                    while (!AtEnd && IsDigit(Current))
                    {
                        _pos++;
                    }
                }

                if (!AtEnd && Current == '.')
                {
                    isDouble = true;
                    _pos++;
                    if (AtEnd || !IsDigit(Current))
                    {
                        throw new FormatException($"Invalid number at position {start}.");
                    }
                    while (!AtEnd && IsDigit(Current))
                    {
                        _pos++;
                    }
                }

                if (!AtEnd && (Current == 'e' || Current == 'E'))
                {
                    isDouble = true;
                    _pos++;
                    if (!AtEnd && (Current == '+' || Current == '-'))
                    {
                        _pos++;
                    }
                    if (AtEnd || !IsDigit(Current))
                    {
                        throw new FormatException($"Invalid number at position {start}.");
                    }
                    while (!AtEnd && IsDigit(Current))
                    {
                        _pos++;
                    }
                }

                var text = _s.Substring(start, _pos - start);
                if (isDouble)
                {
                    return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
                }

                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                {
                    return l;
                }
                // Integer too large for long - fall back to double.
                return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private static bool IsDigit(char c) => c >= '0' && c <= '9';

            private void Expect(char expected)
            {
                if (AtEnd || Current != expected)
                {
                    throw new FormatException($"Expected '{expected}' at position {_pos}.");
                }
                _pos++;
            }
        }
    }
}
