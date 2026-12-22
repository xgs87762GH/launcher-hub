#pragma warning disable CA1720 // legacy Json.Int name kept for compatibility
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LauncherHub.Core;

/// <summary>
/// Small JSON facade kept compatible with the legacy launcher-hub helpers. It exposes plain
/// dictionaries/lists so existing manifest and automation code can be ported without rewriting
/// every field access.
/// </summary>
public static class Json
{
    private const int MaxDocumentChars = 16 * 1024 * 1024;

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        MaxDepth = 256,
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions IndentedWriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    public static Dictionary<string, object> ParseObject(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new Dictionary<string, object>();
        if (text.Length > MaxDocumentChars) throw new InvalidOperationException("JSON 文档超过 16 MB 上限");
        using JsonDocument doc = JsonDocument.Parse(text, ReadOptions);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            ? (Dictionary<string, object>)ToValue(doc.RootElement)
            : new Dictionary<string, object>();
    }

    public static string Stringify(object? value)
    {
        return JsonSerializer.Serialize(value, WriteOptions);
    }

    public static string StringifyIndented(object? value)
    {
        return JsonSerializer.Serialize(value, IndentedWriteOptions);
    }

    public static object? Get(Dictionary<string, object>? d, string key)
    {
        if (d is null) return null;
        return d.TryGetValue(key, out object? value) ? value : null;
    }

    public static string? Str(Dictionary<string, object>? d, string key, string? fallback = null)
    {
        object? v = Get(d, key);
        if (v is null) return fallback;
        return v as string ?? Convert.ToString(v, CultureInfo.InvariantCulture);
    }

    public static bool Bool(Dictionary<string, object>? d, string key, bool fallback)
    {
        object? v = Get(d, key);
        if (v is null) return fallback;
        if (v is bool b) return b;
        return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out bool parsed) ? parsed : fallback;
    }

    public static int Int(Dictionary<string, object>? d, string key, int fallback)
    {
        object? v = Get(d, key);
        if (v is null) return fallback;
        try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
        catch { return fallback; }
    }

    public static Dictionary<string, object>? Obj(Dictionary<string, object>? d, string key)
    {
        return Get(d, key) as Dictionary<string, object>;
    }

    public static List<string> StrList(Dictionary<string, object>? d, string key)
    {
        var result = new List<string>();
        object? v = Get(d, key);
        if (v is IEnumerable seq && v is not string)
        {
            foreach (object? item in seq)
            {
                if (item is null) continue;
                result.Add(item as string ?? Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty);
            }
            return result;
        }
        if (v is string single && !string.IsNullOrEmpty(single)) result.Add(single);
        return result;
    }

    public static List<int> IntList(Dictionary<string, object>? d, string key)
    {
        var result = new List<int>();
        object? v = Get(d, key);
        if (v is IEnumerable seq && v is not string)
        {
            foreach (object? item in seq)
            {
                try { result.Add(Convert.ToInt32(item, CultureInfo.InvariantCulture)); }
                catch { /* ignore malformed port */ }
            }
            return result;
        }
        if (v is not null)
        {
            try { result.Add(Convert.ToInt32(v, CultureInfo.InvariantCulture)); }
            catch { /* ignore malformed value */ }
        }
        return result;
    }

    public static List<object> Items(Dictionary<string, object>? d, string key)
    {
        var result = new List<object>();
        object? v = Get(d, key);
        if (v is null || v is string) return result;
        if (v is IEnumerable seq)
        {
            foreach (object? item in seq)
            {
                if (item is not null) result.Add(item);
            }
        }
        return result;
    }

    public static Dictionary<string, string> StrMap(Dictionary<string, object>? d, string key)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, object>? obj = Obj(d, key);
        if (obj is null) return result;
        foreach (KeyValuePair<string, object> kv in obj)
            result[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture) ?? string.Empty;
        return result;
    }

    private static object ToValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var map = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                    map[property.Name] = ToValue(property.Value);
                return map;
            }
            case JsonValueKind.Array:
            {
                var list = new List<object>();
                foreach (JsonElement item in element.EnumerateArray())
                    list.Add(ToValue(item));
                return list;
            }
            case JsonValueKind.String:
                return element.GetString() ?? string.Empty;
            case JsonValueKind.Number:
                if (element.TryGetInt32(out int i)) return i;
                if (element.TryGetInt64(out long l)) return l;
                return element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                return null!;
        }
    }
}
