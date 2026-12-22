using System;
using System.Collections.Generic;
using System.IO;

namespace LauncherHub.Core.Manifests;

public enum ShellKind
{
    PowerShell,
    Cmd,
    Direct,
}

public enum AppProfile
{
    Service,
    Process,
    Action,
}

public enum AppRunState
{
    Unknown,
    Stopped,
    Starting,
    Running,
    Degraded,
    Stopping,
    Error,
}

public sealed class RunSpec
{
    public ShellKind Shell { get; set; } = ShellKind.PowerShell;

    public string? Start { get; set; }

    public string? Stop { get; set; }

    public string? Restart { get; set; }

    public string? Status { get; set; }

    public string? Log { get; set; }

    public bool StatusJson { get; set; }

    public int TimeoutSeconds { get; set; } = 120;

    public Dictionary<string, string> Env { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? For(string key) => key switch
    {
        "start" => Start,
        "stop" => Stop,
        "restart" => Restart,
        "status" => Status,
        _ => null,
    };

    public bool HasCommand(string key) => !string.IsNullOrWhiteSpace(For(key));
}

public sealed class AutomationSpec
{
    public bool AllowAutoStart { get; set; } = true;

    public bool AllowAutoStop { get; set; }

    public int GraceSeconds { get; set; } = 30;

    public int ConfirmSeconds { get; set; } = 60;
}

public sealed class ProbeSpec
{
    public const string KindNone = "none";
    public const string KindHttp = "http";
    public const string KindPort = "port";
    public const string KindTcp = "tcp";
    public const int DefaultTimeoutMs = 3000;

    public string Kind { get; set; } = KindNone;

    public string? Url { get; set; }

    public string? Host { get; set; }

    public int Port { get; set; }

    public List<int> Ports { get; set; } = new();

    public int TimeoutMs { get; set; } = 3000;

    public int ExpectStatus { get; set; }

    public bool IsHttp => string.Equals(Kind, KindHttp, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(Url);

    public bool IsTcp => string.Equals(Kind, KindTcp, StringComparison.Ordinal) &&
                         !string.IsNullOrWhiteSpace(Host) &&
                         Port > 0;
}

public sealed class SourceInfo
{
    public string? Kind { get; set; }

    public string? Path { get; set; }
}

public sealed class AppManifest
{
    public const string CurrentSchema = "launcher-hub/v1";
    public const string ProfileService = "service";
    public const string ProfileProcess = "process";
    public const string ProfileAction = "action";

    public string Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string? Description { get; set; }

    public string Group { get; set; } = "未分组";

    public int Order { get; set; } = 100;

    public string? Icon { get; set; }

    public string? WorkingDirectory { get; set; }

    public string? HomeUrl { get; set; }

    public List<int> Ports { get; set; } = new();

    public List<string> ExpectProcess { get; set; } = new();

    public List<string> ExpectCommandLine { get; set; } = new();

    public List<string> ExpectPath { get; set; } = new();

    public List<string> DependsOn { get; set; } = new();

    public string? Profile { get; set; }

    public bool Elevated { get; set; }

    public bool Singleton { get; set; } = true;

    public RunSpec Run { get; set; } = new();

    public ProbeSpec Health { get; set; } = new();

    public AutomationSpec Automation { get; set; } = new();

    public SourceInfo? Source { get; set; }

    /// <summary>Absolute path of the JSON file this manifest was loaded from; not serialized.</summary>
    public string ManifestPath { get; set; } = string.Empty;

    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? (string.IsNullOrEmpty(Id) ? "?" : Id)
        : Name;

    /// <summary>
    /// A valid explicit profile wins. Otherwise a status script, ports or a health probe means
    /// service, a process name means process, and everything else is a one-shot action.
    /// </summary>
    public AppProfile EffectiveProfile
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Profile))
            {
                switch (Profile.Trim().ToLowerInvariant())
                {
                    case ProfileService:
                        return AppProfile.Service;
                    case ProfileProcess:
                        return AppProfile.Process;
                    case ProfileAction:
                        return AppProfile.Action;
                }
            }

            bool hasPorts = Ports.Count > 0 || Health.Ports.Count > 0 || Health.Port > 0;
            if (!string.IsNullOrWhiteSpace(Run.Status)) return AppProfile.Service;
            if (hasPorts || Health.IsHttp || Health.IsTcp) return AppProfile.Service;
            if (ExpectProcess.Count > 0) return AppProfile.Process;
            return AppProfile.Action;
        }
    }

    /// <summary>Working directory used when spawning; falls back to the manifest directory.</summary>
    public string EffectiveDirectory
    {
        get
        {
            string? resolved = ManifestPaths.ResolveDirectory(WorkingDirectory, ManifestPath);
            if (!string.IsNullOrEmpty(resolved) && Directory.Exists(resolved))
                return resolved;

            if (!string.IsNullOrEmpty(ManifestPath))
                return Path.GetDirectoryName(Path.GetFullPath(ManifestPath)) ?? Environment.CurrentDirectory;

            return Environment.CurrentDirectory;
        }
    }

    public IEnumerable<int> AllPorts()
    {
        HashSet<int> seen = new();
        foreach (int port in Ports)
        {
            if (seen.Add(port)) yield return port;
        }

        foreach (int port in Health.Ports)
        {
            if (seen.Add(port)) yield return port;
        }
    }

    public string DependsOnText => DependsOn.Count == 0 ? string.Empty : string.Join(", ", DependsOn);

    /// <summary>Creates an independent copy suitable for editing without touching the loaded model.</summary>
    public AppManifest Clone()
    {
        AppManifest copy = new()
        {
            Schema = Schema,
            Id = Id,
            Name = Name,
            Description = Description,
            Group = Group,
            Order = Order,
            Icon = Icon,
            WorkingDirectory = WorkingDirectory,
            HomeUrl = HomeUrl,
            Profile = Profile,
            Elevated = Elevated,
            Singleton = Singleton,
            Run = new RunSpec
            {
                Shell = Run.Shell,
                Start = Run.Start,
                Stop = Run.Stop,
                Restart = Run.Restart,
                Status = Run.Status,
                Log = Run.Log,
                StatusJson = Run.StatusJson,
                TimeoutSeconds = Run.TimeoutSeconds,
            },
            Health = new ProbeSpec
            {
                Kind = Health.Kind,
                Url = Health.Url,
                Host = Health.Host,
                Port = Health.Port,
                TimeoutMs = Health.TimeoutMs,
                ExpectStatus = Health.ExpectStatus,
            },
            Automation = new AutomationSpec
            {
                AllowAutoStart = Automation.AllowAutoStart,
                AllowAutoStop = Automation.AllowAutoStop,
                GraceSeconds = Automation.GraceSeconds,
                ConfirmSeconds = Automation.ConfirmSeconds,
            },
            Source = Source is null ? null : new SourceInfo { Kind = Source.Kind, Path = Source.Path },
            ManifestPath = ManifestPath,
        };
        copy.Ports.AddRange(Ports);
        copy.ExpectProcess.AddRange(ExpectProcess);
        copy.ExpectCommandLine.AddRange(ExpectCommandLine);
        copy.ExpectPath.AddRange(ExpectPath);
        copy.DependsOn.AddRange(DependsOn);
        copy.Health.Ports.AddRange(Health.Ports);
        foreach (KeyValuePair<string, string> pair in Run.Env) copy.Run.Env[pair.Key] = pair.Value;
        return copy;
    }
}
