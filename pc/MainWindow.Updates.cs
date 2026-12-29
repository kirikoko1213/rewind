using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using Velopack;

namespace Rewind.Pc;

public partial class MainWindow
{
    private readonly CancellationTokenSource updateCancellation = new();
    private RewindUpdateManager? updateManager;
    private UpdateInfo? availableUpdate;
    private bool updateBusy;
    private bool downloadedUpdate;
    private bool windowClosed;
    private DispatcherTimer? updateToastTimer;

    private async void OnFirstRender(object? sender, EventArgs args)
    {
        ContentRendered -= OnFirstRender;
        await CheckForUpdates(manual: false);
    }

    private async void CheckUpdate(object sender, RoutedEventArgs args) => await CheckForUpdates(manual: true);

    private async Task CheckForUpdates(bool manual)
    {
        if (updateBusy || windowClosed)
            return;

        updateBusy = true;
        checkUpdateMenuItem.IsEnabled = false;
        RefreshUpdateButton();
        var installed = "更新";
        UpdateInfo? release = null;
        string? notice = null;
        try
        {
            updateManager ??= RewindUpdateManager.Create();
            if (!updateManager.IsInstalled)
            {
                notice = "请从 Rewind 安装包或可更新便携包启动。";
                updateText.Text = notice;
            }
            else
            {
                installed = $"当前版本 {updateManager.CurrentVersion}";
                updateText.Text = $"{installed} · 正在检查更新…";
                release = await updateManager.CheckForUpdatesAsync();
                if (windowClosed)
                    return;
                if (availableUpdate?.TargetFullRelease.Version != release?.TargetFullRelease.Version)
                    downloadedUpdate = false;
                availableUpdate = release;
                updateText.Text = release is null ? $"{installed} · 已是最新版本"
                    : $"{installed} · 发现新版 {release.TargetFullRelease.Version}";
            }
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to check for Rewind updates: {0}", error);
            if (!windowClosed)
            {
                notice = error is CryptographicException ? $"{installed} · 更新索引签名校验失败"
                    : manual ? $"{installed} · 检查失败，请确认更新源可以访问。" : installed;
                updateText.Text = notice;
            }
        }
        finally
        {
            FinishUpdateOperation();
        }

        if (!manual || windowClosed)
            return;
        if (notice is not null)
        {
            ShowUpdateToast(notice);
            return;
        }
        if (release is null)
        {
            ShowUpdateToast($"{installed} · 已是最新版本");
            return;
        }

        var canInstallNow = session is null && lobbyConnection is null;
        var accepted = UpdateAvailableWindow.Ask(this, $"{updateManager!.CurrentVersion}",
            $"{release.TargetFullRelease.Version}", canInstallNow);
        if (!accepted || !canInstallNow || windowClosed || session is not null || lobbyConnection is not null)
            return;
        await InstallUpdateAsync(release);
    }

    private async void InstallUpdate(object sender, RoutedEventArgs args)
    {
        if (availableUpdate is not { } update)
            return;
        await InstallUpdateAsync(update);
    }

    private async Task InstallUpdateAsync(UpdateInfo update)
    {
        if (updateManager is null || session is not null || lobbyConnection is not null || updateBusy)
            return;

        updateBusy = true;
        checkUpdateMenuItem.IsEnabled = false;
        RefreshUpdateButton();
        var target = update.TargetFullRelease;
        try
        {
            if (!downloadedUpdate)
            {
                updateText.Text = $"正在下载 {target.Version}…";
                IProgress<int> progress = new Progress<int>(percent =>
                {
                    if (!windowClosed && updateBusy && !downloadedUpdate)
                        updateText.Text = $"正在下载 {target.Version} · {percent}%";
                });
                await updateManager.DownloadUpdatesAsync(update, progress.Report, updateCancellation.Token);
                downloadedUpdate = true;
            }

            if (windowClosed)
                return;
            if (session is not null || lobbyConnection is not null)
            {
                updateText.Text = $"{target.Version} 已下载 · 退出游戏后可重启更新";
                return;
            }
            if (HasOtherPlayerInstance())
            {
                updateText.Text = $"{target.Version} 已下载 · 请关闭其他 Rewind 窗口再重启更新";
                return;
            }

            await updateManager.VerifyBeforeInstall(target, updateCancellation.Token);
            if (windowClosed)
                return;
            if (session is not null || lobbyConnection is not null)
            {
                updateText.Text = $"{target.Version} 已下载 · 退出游戏后可重启更新";
                return;
            }

            RewindData.PreserveArcadeCore();
            updateText.Text = $"正在重启并安装 {target.Version}…";
            updateManager.WaitExitThenApplyUpdates(target, silent: true);
            Close();
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to download or apply Rewind update {0}: {1}", target.Version, error);
            if (error is CryptographicException)
                downloadedUpdate = false;
            if (!windowClosed)
                updateText.Text = downloadedUpdate
                    ? "无法准备重启更新，请检查文件访问权限后重试。"
                    : "更新下载或校验失败，请重试。";
        }
        finally
        {
            FinishUpdateOperation();
        }
    }

    private void FinishUpdateOperation()
    {
        updateBusy = false;
        if (windowClosed)
            return;

        checkUpdateMenuItem.IsEnabled = updateManager?.IsInstalled != false;
        RefreshUpdateButton();
    }

    private void RefreshUpdateButton()
    {
        installUpdateMenuItem.Visibility = availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
        installUpdateMenuItem.Header = downloadedUpdate ? "重启更新" : "更新并重启";
        installUpdateMenuItem.IsEnabled = !updateBusy && session is null && lobbyConnection is null;
        installUpdateMenuItem.ToolTip = session is null && lobbyConnection is null
            ? availableUpdate?.TargetFullRelease.NotesMarkdown : "退出游戏或取消联机房间后可以更新。";
    }

    private void ShowUpdateToast(string message)
    {
        if (windowClosed)
            return;

        updateToastText.Text = message;
        updateToast.Visibility = Visibility.Visible;
        updateToastTimer?.Stop();
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2.6),
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!ReferenceEquals(updateToastTimer, timer))
                return;
            updateToast.Visibility = Visibility.Collapsed;
            updateToastTimer = null;
        };
        updateToastTimer = timer;
        timer.Start();
    }

    private static bool HasOtherPlayerInstance()
    {
        using var current = Process.GetCurrentProcess();
        var instances = Process.GetProcessesByName(current.ProcessName);
        try
        {
            foreach (var instance in instances)
            {
                try
                {
                    if (instance.Id != current.Id
                        && string.Equals(instance.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (InvalidOperationException)
                {
                    // The other process closed while it was being inspected.
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Another user's process may not be readable.
                }
            }
            return false;
        }
        finally
        {
            foreach (var instance in instances)
                instance.Dispose();
        }
    }

}
