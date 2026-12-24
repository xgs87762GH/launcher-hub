using System;
using System.Runtime.InteropServices;
using System.Text;
using LauncherHub.Core.Registration;

namespace LauncherHub.Platform.Desktop;

/// <summary>Reads Windows shell shortcuts through the Unicode IShellLinkW COM interface.</summary>
public sealed class DesktopShortcutReader : IShortcutReader
{
    private const string ShellLinkClsid = "00021401-0000-0000-C000-000000000046";

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public ShortcutInfo? ReadLink(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        object? com = null;
        try
        {
            Type? type = Type.GetTypeFromCLSID(new Guid(ShellLinkClsid));
            if (type is null) return null;
            com = Activator.CreateInstance(type);
            if (com is null) return null;
            ((IPersistFile)com).Load(path, 0);
            IShellLinkW link = (IShellLinkW)com;
            StringBuilder target = new(1024);
            StringBuilder workDir = new(1024);
            StringBuilder iconPath = new(1024);
            StringBuilder description = new(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            link.GetWorkingDirectory(workDir, workDir.Capacity);
            link.GetIconLocation(iconPath, iconPath.Capacity, out int iconIndex);
            link.GetDescription(description, description.Capacity);
            string icon = iconPath.ToString();
            if (icon.Length > 0) icon = icon + "," + iconIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return new ShortcutInfo
            {
                LinkPath = path,
                TargetPath = target.ToString(),
                WorkingDirectory = workDir.ToString(),
                IconLocation = icon,
                Description = description.ToString(),
                Name = System.IO.Path.GetFileNameWithoutExtension(path),
            };
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (com is not null && Marshal.IsComObject(com))
            {
                try { Marshal.FinalReleaseComObject(com); } catch { }
            }
        }
    }
}
