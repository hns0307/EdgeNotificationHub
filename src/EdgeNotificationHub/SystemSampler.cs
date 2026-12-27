using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EdgeNotificationHub;

internal sealed record ProcessRow(int Pid, string Name, double? Cpu, long? Bytes, double? Gpu)
{
    public string Label => Name;
    public string ProcessId => $"PID {Pid}";
    public string CpuText => Percent(Cpu);
    public string GpuText => Percent(Gpu);
    public string MemoryText => Bytes switch
    {
        null => "—",
        >= 1073741824 => $"{Bytes / 1073741824d:0.00} G",
        _ => $"{Bytes / 1048576d:0.0} M"
    };
    private static string Percent(double? value) => value.HasValue ? $"{value:0.0}%" : "—";
}

internal sealed record SystemSample(double? Cpu, double? Memory, double? Gpu, string RamInfo,
    int? Count, ProcessRow[]? Processes, bool Warming, DateTime Time);

internal interface ISystemSampler : IDisposable
{
    Task<SystemSample> ReadAsync(bool includeProcesses);
}

internal sealed class SystemSampler : ISystemSampler
{
    public Task<SystemSample> ReadAsync(bool includeProcesses) => Task.Run(() => Read(includeProcesses));

    private readonly CounterSeries gpu = new(@"\GPU Engine(*)\Utilization Percentage");
    private readonly CounterSeries cpuCounters = new(@"\Process V2(*)\% Processor Time");
    private (long Idle, long Total)? previous;
    private Dictionary<(int Pid, long Start), long> processTimes = [];
    private long lastSample;
    private bool started;

    internal static double? Utilization(long delta, long total) =>
        total <= 0 || delta < 0 ? null : Math.Clamp(100.0 * delta / total, 0, 100);

    internal SystemSample Read(bool includeProcesses)
    {
        long stamp = Environment.TickCount64;
        bool warmup = !started || stamp - lastSample > 6000;
        if (warmup)
        {
            previous = null;
            processTimes.Clear();
            gpu.Dispose();
            cpuCounters.Dispose();
        }
        lastSample = stamp;
        started = true;
        double? cpu = null;
        long elapsed = 0;
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long total = kernel + user;
            if (previous is { } before && idle >= before.Idle)
            {
                elapsed = total - before.Total;
                cpu = Utilization(elapsed - (idle - before.Idle), elapsed);
            }
            previous = (idle, total);
        }
        else previous = null;

        double? memory = null;
        string ram = "物理内存暂不可用";
        int? count = null;
        if (GetPerformanceInfo(out var info, Marshal.SizeOf<PerformanceInfo>()) &&
            info.PhysicalTotal > 0 && info.PhysicalTotal >= info.PhysicalAvailable)
        {
            count = (int)info.ProcessCount;
            double gib = info.PageSize / 1073741824d;
            double used = info.PhysicalTotal - info.PhysicalAvailable;
            memory = 100 * used / info.PhysicalTotal;
            ram = $"已用 {used * gib:0.0} / {info.PhysicalTotal * gib:0.0} GiB";
        }

        var graphics = GpuSample.FromEngines(gpu.Read());
        ProcessRow[]? processes = null;
        if (includeProcesses)
        {
            try { processes = ReadProcesses(elapsed, graphics); }
            catch (Exception ex) when (IsUnavailable(ex)) { processTimes.Clear(); }
        }
        else
        {
            processTimes.Clear();
            cpuCounters.Dispose();
        }
        return new(cpu, memory, graphics?.Peak, ram, processes?.Length ?? count, processes, warmup, DateTime.Now);
    }

    private ProcessRow[] ReadProcesses(long elapsed, GpuSample? graphics)
    {
        var coreCount = Math.Max(1u, GetActiveProcessorCount(ushort.MaxValue));
        Dictionary<int, double> counters = [];
        foreach (var (instance, percent) in cpuCounters.Read())
        {
            int colon = instance.LastIndexOf(':');
            if (colon > 0 && int.TryParse(instance.AsSpan(colon + 1), out var id) &&
                double.IsFinite(percent) && percent >= 0)
                counters[id] = Math.Min(100, percent / coreCount);
        }
        List<ProcessRow> rows = [];
        Dictionary<(int, long), long> next = [];
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                int pid = process.Id;
                if (pid == 0) continue; // Idle is already excluded from total CPU.
                string name = "未知进程";
                long? bytes = null;
                double? cpu = null;
                try
                {
                    name = process.ProcessName;
                    bytes = process.WorkingSet64;
                    if (counters.TryGetValue(pid, out double load))
                        cpu = load;
                    else
                    {
                        var key = (pid, process.StartTime.ToFileTimeUtc());
                        long ticks = process.TotalProcessorTime.Ticks;
                        if (processTimes.TryGetValue(key, out long prior))
                            cpu = Utilization(ticks - prior, elapsed);
                        next[key] = ticks;
                    }
                }
                catch (Exception ex) when (IsUnavailable(ex))
                {
                    // Protected or exiting process. Retain only fields already available.
                }
                double? usage = graphics is not null && graphics.ByProcess.TryGetValue(pid, out var value) ? value : null;
                rows.Add(new(pid, name, cpu, bytes, usage));
            }
        }
        processTimes = next;
        return rows.ToArray();
    }

    private static bool IsUnavailable(Exception ex) => ex is Win32Exception or InvalidOperationException
        or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    public void Dispose()
    {
        gpu.Dispose();
        cpuCounters.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetActiveProcessorCount(ushort group);

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable,
            SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("psapi.dll")]
    private static extern bool GetPerformanceInfo(out PerformanceInfo info, int size);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
