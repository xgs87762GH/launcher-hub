using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LauncherHub.Core.Manifests;
using LauncherHub.Core.Registration;
using LauncherHub.Platform;

namespace LauncherHub.App.Services;

/// <summary>Runs registration inference off the UI thread and owns the apps-directory write path.</summary>
public sealed class RegistrationCoordinator
{
    private readonly IAppPaths _paths;
    private readonly ManifestRepository _repository;
    private readonly IShortcutReader? _shortcutReader;

    public RegistrationCoordinator(IAppPaths paths, ManifestRepository repository, IShortcutReader? shortcutReader)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _shortcutReader = shortcutReader;
    }

    public Task<List<RegisterResult>> PreviewAsync(IReadOnlyList<string> paths) =>
        Task.Run(() => Registrar.RegisterMany(paths, _paths.AppsDirectory, _repository.Load(),
            new RegisterOptions { DryRun = true }, _shortcutReader));

    public Task<List<RegisterResult>> CommitAsync(IReadOnlyList<string> paths, bool overwrite) =>
        Task.Run(() =>
        {
            _paths.EnsureDirectory(_paths.AppsDirectory);
            return Registrar.RegisterMany(paths, _paths.AppsDirectory, _repository.Load(),
                new RegisterOptions { DryRun = false, Overwrite = overwrite }, _shortcutReader);
        });
}
