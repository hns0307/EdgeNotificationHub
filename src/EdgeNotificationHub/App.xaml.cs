using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;

namespace EdgeNotificationHub;

public partial class App : Application
{
    private Mutex? profileLock;
    private bool ownsLock;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            string path = ProfilePath(e.Args);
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
            if (!ownsLock)
            {
                MessageBox.Show("此布局已在运行。可用边缘细条或全局快捷键呼出面板。", "Edge Notification Hub");
                Shutdown();
                return;
            }

            var store = new LayoutStore(path);
            var layout = store.ReadForStartup(() => MessageBox.Show(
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
            panel.Start();
            if (e.Args.Length == 0 && !store.Temporary)
                panel.RestoreGitHub(new GitHubVault(Path.Combine(Path.GetDirectoryName(path)!, "github.dpapi")));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or JsonException or ArgumentException)
        {
            MessageBox.Show($"无法打开本地布局。{error.Message}", "Edge Notification Hub", MessageBoxButton.OK, MessageBoxImage.Error);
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
        if (ownsLock)
            profileLock?.ReleaseMutex();
        profileLock?.Dispose();
        base.OnExit(e);
    }
}
