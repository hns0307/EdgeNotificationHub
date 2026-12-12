using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace EdgeNotificationHub;

internal sealed record GpuSample(double Peak, Dictionary<int, double> ByProcess)
{
    internal static GpuSample? FromEngines(IEnumerable<(string Name, double Value)> readings)
    {
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        Dictionary<(int Pid, string Engine), double> usage = [];
        foreach (var (name, value) in readings)
        {
            // Keep adapter LUID, physical node and engine index separate across GPUs.
            int split = name.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
            if (split <= 4 || !name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(name.AsSpan(4, split - 4), out int pid) ||
                !double.IsFinite(value) || value < 0)
                continue;
            int type = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            string engine = name[split..(type > split ? type : name.Length)];
            engines[engine] = engines.GetValueOrDefault(engine) + value;
            usage[(pid, engine)] = usage.GetValueOrDefault((pid, engine)) + value;
        }
        if (engines.Count == 0)
            return null;
        return new(Math.Min(100, engines.Values.Max()), usage.GroupBy(p => p.Key.Pid)
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Max(p => p.Value))));
    }
}

internal sealed class CounterSeries(string path) : IDisposable
{
    private const uint MoreData = 0x800007D2;
    // A process may use multiple cores. Normalize only after collecting the uncapped value.
    private const uint DoubleFormat = 0x200 | 0x8000;
    private QueryHandle? query;
    private nint counter;
    private bool warmed;

    internal List<(string Name, double Value)> Read()
    {
        try { return Collect() ?? []; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            Dispose();
            return [];
        }
    }

    private List<(string, double)>? Collect()
    {
        if (query == null)
        {
            if (PdhOpenQueryW(null, 0, out query) != 0 ||
                PdhAddEnglishCounterW(query, path, 0, out counter) != 0)
            {
                Dispose();
                return null;
            }
        }
        if (PdhCollectQueryData(query) != 0)
        {
            Dispose();
            return null;
        }
        if (!warmed)
        {
            warmed = true;
            return null;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint bytes = 0;
            if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out _, 0) != MoreData ||
                bytes == 0 || bytes > 32 * 1024 * 1024)
                return null;
            var buffer = Marshal.AllocHGlobal((int)bytes);
            try
            {
                uint status = PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref bytes, out uint count, buffer);
                if (status == MoreData) continue;
                int stride = Marshal.SizeOf<CounterItem>();
                if (status != 0 || count > bytes / stride) return null;
                List<(string, double)> values = new((int)count);
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + stride * i);
                    if (item.Status is 0 or 1 && Marshal.PtrToStringUni(item.Name) is { } name)
                        values.Add((name, item.Value));
                }
                return values;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return null;
    }

    public void Dispose()
    {
        query?.Dispose();
        query = null;
        warmed = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public uint Status;
        public double Value;
    }

    private sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public QueryHandle() : base(true) { }
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, nuint user, out QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(QueryHandle query, string path, nuint user, out nint counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(QueryHandle query);
    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bytes, out uint count, nint buffer);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);
}
