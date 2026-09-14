using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Turns a duck-typed command's return value into the string carried in the response's
    /// <c>message</c> field (design section 1, "Result serialization"). Strings pass through untouched;
    /// everything else is normalized into the exact object model <see cref="JsonCodec"/> accepts
    /// (string / bool / long / double / IDictionary&lt;string, object?&gt; / IEnumerable / null) and
    /// serialized, so a query snippet can return a dictionary or a list and the CLI prints JSON.
    ///
    /// Hardening notes: the value comes from a hot-loaded, untrusted assembly, so normalization is
    /// depth-limited (cycles and deeply nested graphs cannot blow the stack), non-finite doubles are
    /// stringified rather than emitted as invalid JSON, and every failure degrades to ToString()
    /// instead of throwing into the invoke path. Revit-free (link-compiled into the unit tests);
    /// depends only on <see cref="JsonCodec"/> plus the BCL.
    /// </summary>
    public static class ResultSerializer
    {
        /// <summary>Maximum object-graph depth walked before a node is degraded to its ToString().</summary>
        private const int MaxDepth = 16;

        /// <summary>
        /// Renders <paramref name="value"/> for the wire: null becomes "", a string is returned as-is,
        /// everything else becomes JSON. Never throws.
        /// </summary>
        public static string ToMessage(object? value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            if (value is string s)
            {
                return s;
            }

            try
            {
                return JsonCodec.Serialize(Normalize(value, 0));
            }
            catch
            {
                return SafeToString(value);
            }
        }

        /// <summary>
        /// Maps an arbitrary object onto the JsonCodec object model. <paramref name="depth"/> counts
        /// containers already entered; past <see cref="MaxDepth"/> a node degrades to its ToString().
        /// </summary>
        private static object? Normalize(object? value, int depth)
        {
            if (value == null)
            {
                return null;
            }

            if (value is string s)
            {
                return s;
            }

            if (value is bool b)
            {
                return b;
            }

            var type = value.GetType();

            // Enums first: a boxed enum is not matched by the integral cases below, and its name is
            // far more useful on the wire than its numeric value.
            if (type.IsEnum)
            {
                return SafeToString(value);
            }

            switch (value)
            {
                case sbyte sb: return (long)sb;
                case byte by: return (long)by;
                case short sh: return (long)sh;
                case ushort us: return (long)us;
                case int i: return (long)i;
                case uint ui: return (long)ui;
                case long l: return l;
                case ulong ul: return ul <= long.MaxValue ? (object)(long)ul : ul.ToString(CultureInfo.InvariantCulture);
                case char c: return c.ToString();
                case float f: return NormalizeDouble(f);
                case double d: return NormalizeDouble(d);
                case decimal dec: return NormalizeDecimal(dec);
            }

            if (depth >= MaxDepth)
            {
                return SafeToString(value);
            }

            if (TryNormalizeDictionary(value, depth, out var dictionary))
            {
                return dictionary;
            }

            if (value is IEnumerable enumerable)
            {
                var list = new List<object?>();
                foreach (var item in enumerable)
                {
                    list.Add(Normalize(item, depth + 1));
                }
                return list;
            }

            return SafeToString(value);
        }

        /// <summary>
        /// Normalizes anything dictionary-shaped - non-generic <see cref="IDictionary"/> and any
        /// generic IDictionary - into a string-keyed dictionary. Keys go through ToString();
        /// duplicates after that collapse (last wins) rather than throwing.
        /// </summary>
        private static bool TryNormalizeDictionary(object value, int depth, out Dictionary<string, object?> result)
        {
            result = null!;
            if (!IsDictionary(value))
            {
                return false;
            }

            var map = new Dictionary<string, object?>();
            foreach (var entry in (IEnumerable)value)
            {
                object? key;
                object? item;

                if (entry is DictionaryEntry de)
                {
                    key = de.Key;
                    item = de.Value;
                }
                else if (entry != null)
                {
                    // KeyValuePair&lt;TKey, TValue&gt; from a generic dictionary's enumerator.
                    var entryType = entry.GetType();
                    var keyProp = entryType.GetProperty("Key");
                    var valueProp = entryType.GetProperty("Value");
                    if (keyProp == null || valueProp == null)
                    {
                        return false;
                    }
                    key = keyProp.GetValue(entry, null);
                    item = valueProp.GetValue(entry, null);
                }
                else
                {
                    continue;
                }

                map[key == null ? string.Empty : SafeToString(key)] = Normalize(item, depth + 1);
            }

            result = map;
            return true;
        }

        private static bool IsDictionary(object value)
        {
            if (value is IDictionary)
            {
                return true;
            }

            foreach (var iface in value.GetType().GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IDictionary<,>))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>JsonCodec refuses NaN/Infinity (they are not valid JSON), so those become strings.</summary>
        private static object NormalizeDouble(double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d))
            {
                return d.ToString(CultureInfo.InvariantCulture);
            }
            return d;
        }

        private static object NormalizeDecimal(decimal dec)
        {
            try
            {
                return NormalizeDouble((double)dec);
            }
            catch (OverflowException)
            {
                return dec.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>ToString() on a hot-loaded object can itself throw; that must not escape.</summary>
        private static string SafeToString(object? value)
        {
            if (value == null)
            {
                return string.Empty;
            }

            try
            {
                return value.ToString() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
