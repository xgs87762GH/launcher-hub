namespace LauncherHub.Core
{
    /// <summary>
    /// One place for the product identity. The version string is also duplicated as an
    /// assembly attribute in src\App\AssemblyInfo.cs and src\Cli\AssemblyInfo.cs, because
    /// those attributes only accept compile-time literals; bump all three together.
    /// </summary>
    public static class HubInfo
    {
        public const string Product = "Launcher Hub";
        public const string Version = "0.22.0";
        public const string Repository = "xgs87762GH/launcher-hub";
        public const string RepositoryUrl = "https://github.com/" + Repository;
        public const string ReleasesUrl = RepositoryUrl + "/releases";
        public const string UpdateFeedUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";
    }
}

