using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LauncherHub.Core.IO;

namespace LauncherHub.App.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    /// <summary>Called when the page becomes visible; pages may refresh volatile data.</summary>
    public virtual Task ActivateAsync() => Task.CompletedTask;

    public async Task ActivateSafeAsync()
    {
        try
        {
            await ActivateAsync().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                                       HttpRequestException or TimeoutException)
        {
            // A status probe must never take down navigation; pages show their own error text.
            AppLog.Warn("页面激活失败 " + GetType().Name + ": " + ex.Message);
        }
    }
}
