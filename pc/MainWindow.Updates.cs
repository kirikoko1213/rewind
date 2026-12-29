using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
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

    private async void OnFirstRender(object? sender, EventArgs args)
    {
        ContentRendered -= OnFirstRender;
        await CheckForUpdates(manual: false);
    }

    private void ShowAbout(object sender, RoutedEventArgs args)
    {
        var version = updateManager?.CurrentVersion?.ToString()
            ?? typeof(App).Assembly.GetName().Version!.ToString(3);
        new AboutWindow(version) { Owner = this }.ShowDialog();
        if (session is not null) gameView.Focus();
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
            }
            else
            {
                installed = $"当前版本 {updateManager.CurrentVersion}";
                if (manual) ShowStatus("正在检查更新…");
                release = await updateManager.CheckForUpdatesAsync();
                if (windowClosed)
                    return;
                if (availableUpdate?.TargetFullRelease.Version != release?.TargetFullRelease.Version)
                    downloadedUpdate = false;
                availableUpdate = release;
                if (!manual && release is not null)
                    ShowStatus($"发现新版 {release.TargetFullRelease.Version}");
            }
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to check for Rewind updates: {0}", error);
            if (!windowClosed)
            {
                notice = error is CryptographicException ? $"{installed} · 更新索引签名校验失败"
                    : manual ? $"{installed} · 检查失败，请确认更新源可以访问。" : installed;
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
            ShowStatus(notice);
            return;
        }
        if (release is null)
        {
            ShowStatus($"{installed} · 已是最新版本");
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
                updateProgress = $"正在下载 {target.Version}…";
                RefreshActivity();
                IProgress<int> progress = new Progress<int>(percent =>
                {
                    if (!windowClosed && updateBusy && !downloadedUpdate)
                    {
                        updateProgress = $"正在下载 {target.Version} · {percent}%";
                        RefreshActivity();
                    }
                });
                await updateManager.DownloadUpdatesAsync(update, progress.Report, updateCancellation.Token);
                downloadedUpdate = true;
            }

            if (windowClosed)
                return;
            if (session is not null || lobbyConnection is not null)
            {
                ShowStatus($"{target.Version} 已下载 · 退出游戏后可重启更新");
                return;
            }
            if (HasOtherPlayerInstance())
            {
                ShowStatus($"{target.Version} 已下载 · 请关闭其他 Rewind 窗口再重启更新");
                return;
            }

            await updateManager.VerifyBeforeInstall(target, updateCancellation.Token);
            if (windowClosed)
                return;
            if (session is not null || lobbyConnection is not null)
            {
                ShowStatus($"{target.Version} 已下载 · 退出游戏后可重启更新");
                return;
            }

            RewindData.PreserveArcadeCore();
            ShowStatus($"正在重启并安装 {target.Version}…");
            updateManager.WaitExitThenApplyUpdates(target, silent: true);
            Close();
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Unable to download or apply Rewind update {0}: {1}", target.Version, error);
            if (error is CryptographicException)
                downloadedUpdate = false;
            if (!windowClosed)
                ShowStatus(downloadedUpdate
                    ? "无法准备重启更新，请检查文件访问权限后重试。"
                    : "更新下载或校验失败，请重试。");
        }
        finally
        {
            FinishUpdateOperation();
        }
    }

    private void FinishUpdateOperation()
    {
        updateProgress = null;
        RefreshActivity();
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
