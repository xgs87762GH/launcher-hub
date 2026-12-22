using System;
using System.IO;
using System.Text;

namespace LauncherHub.Core.Manifests;

/// <summary>
/// Resolves manifest paths without assuming Windows syntax: relative paths are anchored at the
/// manifest file, ~ points at the user profile, and %NAME% / ${NAME} expand environment variables.
/// </summary>
public static class ManifestPaths
{
    public static string? Expand(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        string text = value.Trim();
        if (text == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            text = Path.Combine(home, text.Substring(2));
        }

        StringBuilder builder = new(text.Length);
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            string? name = null;
            int consumed = 0;

            if (c == '%')
            {
                int end = text.IndexOf('%', i + 1);
                if (end > i + 1)
                {
                    name = text.Substring(i + 1, end - i - 1);
                    consumed = end - i + 1;
                }
            }
            else if (c == '$' && i + 1 < text.Length && text[i + 1] == '{')
            {
                int end = text.IndexOf('}', i + 2);
                if (end > i + 2)
                {
                    name = text.Substring(i + 2, end - i - 2);
                    consumed = end - i + 1;
                }
            }

            if (name is null)
            {
                builder.Append(c);
                i++;
                continue;
            }

            string? replacement = Environment.GetEnvironmentVariable(name);
            if (replacement is null)
                builder.Append(text, i, consumed);
            else
                builder.Append(replacement);

            i += consumed;
        }

        return builder.ToString();
    }

    /// <summary>Resolves a path relative to the directory of <paramref name="relativeToFile"/>.</summary>
    public static string? Resolve(string? path, string? relativeToFile)
    {
        string? expanded = Expand(path);
        if (string.IsNullOrEmpty(expanded)) return null;

        if (Path.DirectorySeparatorChar != '\\')
            expanded = expanded.Replace('\\', Path.DirectorySeparatorChar);

        if (!Path.IsPathRooted(expanded))
        {
            string baseDirectory = string.IsNullOrEmpty(relativeToFile)
                ? Environment.CurrentDirectory
                : Path.GetDirectoryName(Path.GetFullPath(relativeToFile)) ?? Environment.CurrentDirectory;
            expanded = Path.Combine(baseDirectory, expanded);
        }

        return Path.GetFullPath(expanded);
    }

    public static string? ResolveDirectory(string? path, string? relativeToFile)
    {
        string? full = Resolve(path, relativeToFile);
        return full?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
