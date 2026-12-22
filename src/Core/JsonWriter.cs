using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>Minimal indented JSON writer (the serializer only produces compact output).</summary>
    public static class JsonWriter
    {
        public static string Pretty(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }

            var map = v as IDictionary<string, object>;
            if (map != null) { WriteObject(sb, map, indent); return; }

            if (v is string) { WriteString(sb, (string)v); return; }
            if (v is bool) { sb.Append(((bool)v) ? "true" : "false"); return; }
            if (v is int || v is long) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is double) { sb.Append(((double)v).ToString("R", CultureInfo.InvariantCulture)); return; }

            var list = v as IEnumerable;
            if (list != null) { WriteArray(sb, list, indent); return; }

            WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        private static void WriteObject(StringBuilder sb, IDictionary<string, object> map, int indent)
        {
            if (map.Count == 0) { sb.Append("{}"); return; }
            sb.Append('{');
            bool first = true;
            foreach (var kv in map)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.AppendLine();
                sb.Append(' ', (indent + 1) * 2);
                WriteString(sb, kv.Key);
                sb.Append(": ");
                Write(sb, kv.Value, indent + 1);
            }
            sb.AppendLine();
            sb.Append(' ', indent * 2);
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable items, int indent)
        {
            var list = new List<object>();
            foreach (var it in items) list.Add(it);
            if (list.Count == 0) { sb.Append("[]"); return; }

            // Scalar-only arrays stay on one line; that is what ports/expectProcess look like.
            bool allScalar = true;
            foreach (var it in list)
            {
                if (it is IDictionary<string, object> || (it is IEnumerable && !(it is string))) { allScalar = false; break; }
            }
            if (allScalar)
            {
                sb.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    Write(sb, list[i], indent);
                }
                sb.Append(']');
                return;
            }

            sb.Append('[');
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.AppendLine();
                sb.Append(' ', (indent + 1) * 2);
                Write(sb, list[i], indent + 1);
            }
            sb.AppendLine();
            sb.Append(' ', indent * 2);
            sb.Append(']');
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
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
