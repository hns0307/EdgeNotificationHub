using System.Diagnostics;
using System.IO;
using System.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    // Run only this check assembly. No installed extensions, user files or external apps.
    private static void RunPipeFixture(string mode, string name)
    {
        using var alive = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        alive.Set();
        if (mode == "stall")
        {
            Thread.Sleep(15000); // finite fallback if the parent fails
            return;
        }
        if (mode == "fail")
        {
            Console.Error.Write(new string('x', 128 * 1024) + "private-stderr");
            Environment.ExitCode = 7;
        }
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        Console.Write(SampleCards);
    }

    private static void CheckExtensionPipes(ExtensionBoard ext, Action refresh, Action stop, Action pump)
    {
        string mode = "stall";
        string name = "";
        bool Alive()
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var handle)) return false;
            using (handle) return handle.WaitOne(0);
        }
        void Until(Func<bool> ready, string requirement)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.Elapsed < TimeSpan.FromSeconds(9))
            {
                Thread.Sleep(15);
                pump();
            }
            Require(ready(), requirement);
        }
        Task<HubCard[]> Launch(string _, CancellationToken cancellation)
        {
            name = "HubExtFixture-" + Guid.NewGuid().ToString("N");
            var start = new ProcessStartInfo(Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment.Clear();
            foreach (string key in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "DOTNET_ROOT", "DOTNET_ROOT_X64" })
                if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
            start.ArgumentList.Add("--check-extension-pipe");
            start.ArgumentList.Add(mode);
            start.ArgumentList.Add(name);
            return ExtensionRunner.ReadProcess(start, cancellation, TimeSpan.FromSeconds(4));
        }
        ext.ReadCards = Launch;
        var timed = ext.Select("isolated-fixture.exe");
        Until(Alive, "stalled fixture started");
        Until(() => timed.IsCompletedSuccessfully && !Alive(), "four-second deadline reaps stalled fixture");
        Require(ext.Status.Contains("4 秒") && ext.CanRefresh && ext.Choices.Length == 0,
            "timeout restores retry without stale content");
        mode = "fail";
        refresh();
        Until(() => !ext.Busy, "stderr larger than pipe drained");
        Require(ext.Status == ExtensionFailure.Exit && ext.CanRefresh && ext.Choices.Length == 0,
            "nonzero exit overrides valid stdout without leaking stderr");
        mode = "ok";
        refresh();
        Until(() => !ext.Busy, "successful retry completed");
        Require(ext.Choices.Single().Title == "时钟", "same selection can recover");
        mode = "stall";
        refresh();
        Until(Alive, "second blocked read started");
        stop();
        string stopped = ext.Status;
        Until(() => !Alive(), "stop releases stalled child");
        Require(!ext.Enabled && !ext.Busy && !ext.CanRefresh && ext.Choices.Length == 0 &&
            stopped.Contains("已停止") && ext.Status == stopped, "stop cannot be overwritten by late pipe completion");
        Console.WriteLine("PASS WPF extension pipes: live blocked child deadline, stderr pressure, nonzero exit, retry and stop");
    }
}
