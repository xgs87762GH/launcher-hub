using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace LauncherHub.Core
{
    /// <summary>
    /// JSON facade. This is the only file coupled to the serializer, so swapping
    /// JavaScriptSerializer for System.Text.Json (net8) is a one-file change.
    /// </summary>
    public static class Json
    {
        // State and manifest files are kilobytes. A 16 MB ceiling stops a corrupt or hostile
        // file from turning a parse into a multi-gigabyte allocation, and is still far above
        // anything the hub legitimately writes.
        private const int MaxDocumentChars = 16 * 1024 * 1024;

        private static readonly JavaScriptSerializer Ser = new JavaScriptSerializer
        {
            MaxJsonLength = MaxDocumentChars,
            RecursionLimit = 256
        };

        public static Dictionary<string, object> ParseObject(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
            return Ser.Deserialize<Dictionary<string, object>>(text) ?? new Dictionary<string, object>();
        }

        public static string Stringify(object value)
        {
            return Ser.Serialize(value);
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            if (d == null) return null;
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(Dictionary<string, object> d, string key, string fallback = null)
        {
            var v = Get(d, key);
            if (v == null) return fallback;
            var s = v as string;
            return s ?? Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            var v = Get(d, key);
            if (v == null) return fallback;
            if (v is bool) return (bool)v;
            bool b;
            return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out b) ? b : fallback;
        }

        public static int Int(Dictionary<string, object> d, string key, int fallback)
        {
            var v = Get(d, key);
            if (v == null) return fallback;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string key)
        {
            return Get(d, key) as Dictionary<string, object>;
        }

        public static List<string> StrList(Dictionary<string, object> d, string key)
        {
            var result = new List<string>();
            var v = Get(d, key);
            // JavaScriptSerializer may hand back object[] or ArrayList; accept any sequence.
            var seq = v as System.Collections.IEnumerable;
            if (seq != null && !(v is string))
            {
                foreach (var item in seq)
                {
                    if (item == null) continue;
                    var s = item as string;
                    result.Add(s ?? Convert.ToString(item, CultureInfo.InvariantCulture));
                }
                return result;
            }
            var single = v as string;
            if (!string.IsNullOrEmpty(single)) result.Add(single);
            return result;
        }

        public static List<int> IntList(Dictionary<string, object> d, string key)
        {
            var result = new List<int>();
            var v = Get(d, key);
            var seq = v as System.Collections.IEnumerable;
            if (seq != null && !(v is string))
            {
                foreach (var item in seq)
                {
                    try { result.Add(Convert.ToInt32(item, CultureInfo.InvariantCulture)); }
                    catch { /* ignored: bad port */ }
                }
                return result;
            }
            if (v != null)
            {
                try { result.Add(Convert.ToInt32(v, CultureInfo.InvariantCulture)); }
                catch { /* ignored */ }
            }
            return result;
        }

        /// <summary>
        /// Reads a JSON array as a list of raw items. JavaScriptSerializer materialises arrays as
        /// object[] (not List&lt;object&gt;), so a direct "as List&lt;object&gt;" cast would silently
        /// drop the whole array.
        /// </summary>
        public static List<object> Items(Dictionary<string, object> d, string key)
        {
            var result = new List<object>();
            var v = Get(d, key);
            if (v == null || v is string) return result;
            var seq = v as System.Collections.IEnumerable;
            if (seq == null) return result;
            foreach (var item in seq) result.Add(item);
            return result;
        }

        public static Dictionary<string, string> StrMap(Dictionary<string, object> d, string key)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var obj = Obj(d, key);
            if (obj == null) return result;
            foreach (var kv in obj)
                result[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            return result;
        }
    }
}
