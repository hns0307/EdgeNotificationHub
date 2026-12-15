using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;

namespace EdgeNotificationHub;

public partial class App : Application
{
    internal bool ResourcesOnly { get; init; }
    private Mutex? profileLock;
    private bool ownsLock;
    private EventWaitHandle? manualLaunch;
    private RegisteredWaitHandle? launchWait;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (ResourcesOnly) return;
        base.OnStartup(e);
        try
        {
            bool login = e.Args is [LoginStartup.Argument, ..];
            var args = login ? e.Args[1..] : e.Args;
            string path = ProfilePath(args);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
            profileLock = new Mutex(false, $@"Local\EdgeNotificationHub.{hash}");
            try
            {
                ownsLock = profileLock.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                ownsLock = true;
            }
            manualLaunch = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\EdgeNotificationHub.Show.{hash}");
            if (!ownsLock)
            {
                if (!login) manualLaunch.Set();
                Shutdown();
                return;
            }

            var store = new LayoutStore(path);
            var layout = store.ReadForStartup(() => !login && MessageBox.Show(
                "布局已损坏或版本不兼容。是否使用临时默认布局？原数据库将保留，本次更改不会保存。也可退出并用 --profile 选择其他布局。",
                "Edge Notification Hub", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes);
            if (layout is null)
            {
                Shutdown(1);
                return;
            }
            HubTheme.Apply(Resources, layout.Theme ?? new());
            var board = new BoardViewModel(layout, store, DemoCards.All, WindowsToastReader.ForCurrentPackage());
            var panel = new HubWindow(board);
            MainWindow = panel;
            panel.Start(login);
            launchWait = ThreadPool.RegisterWaitForSingleObject(manualLaunch, (_, _) =>
                Dispatcher.BeginInvoke(panel.ShowIfHidden), null, Timeout.Infinite, false);
            if (args.Length == 0 && !store.Temporary)
                panel.RestoreGitHub(new GitHubVault(Path.Combine(Path.GetDirectoryName(path)!, "github.dpapi")));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or JsonException or ArgumentException)
        {
            if (e.Args is not [LoginStartup.Argument, ..]) MessageBox.Show($"无法打开本地布局。{error.Message}", "Edge Notification Hub", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string ProfilePath(string[] args) => args switch
    {
        [] => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EdgeNotificationHub", "layout.db"),
        ["--profile", var path] => Path.GetFullPath(path),
        _ => throw new ArgumentException("可选参数为 --profile <布局数据库路径>。")
    };

    protected override void OnExit(ExitEventArgs e)
    {
        launchWait?.Unregister(null);
        manualLaunch?.Dispose();
        if (ownsLock)
            profileLock?.ReleaseMutex();
        profileLock?.Dispose();
        base.OnExit(e);
    }
}
