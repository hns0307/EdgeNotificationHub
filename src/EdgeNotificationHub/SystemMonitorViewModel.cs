using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace EdgeNotificationHub;

internal sealed partial class SystemMonitorViewModel : ObservableObject
{
    [ObservableProperty] private bool open;
    [ObservableProperty] private bool paused;
    [ObservableProperty] private string search = "";
    [ObservableProperty] private string status = "正在采样";
    [ObservableProperty] private string updated = "";
    [ObservableProperty] private string cpu = "…";
    [ObservableProperty] private string memory = "…";
    [ObservableProperty] private string gpu = "…";
    [ObservableProperty] private string ramInfo = "正在读取物理内存";
    [ObservableProperty] private string gpuInfo = "正在采样";
    [ObservableProperty] private double cpuLoad;
    [ObservableProperty] private double memoryLoad;
    [ObservableProperty] private double gpuLoad;
    [ObservableProperty] private string summary = "正在采样";
    [ObservableProperty] private string hint = "正在采样";
    [ObservableProperty] private string pauseLabel = "暂停";
    [ObservableProperty] private string processHeader = "进程";
    [ObservableProperty] private string cpuHeader = "CPU ↓";
    [ObservableProperty] private string ramHeader = "内存";
    [ObservableProperty] private string gpuHeader = "GPU";
    [ObservableProperty] private ProcessRow[] rows = [];
    [ObservableProperty] private string empty = "正在读取进程…";

    [ObservableProperty] private string subtotal = "";
    // Only a completed sample can have zero matches. While waiting or after a
    // failed read, changing the search or sort must preserve the current hint.
    private ProcessRow[]? all;
    private string sort = "cpu";
    private bool descending = true;

    internal void Apply(SystemSample data)
    {
        if (Paused) return;
        Cpu = Format(data.Cpu, data.Warming);
        Memory = Format(data.Memory, false);
        Gpu = Format(data.Gpu, data.Warming);
        CpuLoad = data.Cpu ?? 0;
        MemoryLoad = data.Memory ?? 0;
        GpuLoad = data.Gpu ?? 0;
        RamInfo = data.RamInfo;
        GpuInfo = data.Gpu.HasValue ? "最忙 GPU 引擎" : data.Warming ? "正在采样" : "GPU 计数器暂不可用";
        Updated = data.Time.ToString("HH:mm:ss");
        Summary = $"CPU {Cpu}  ·  内存 {Memory}  ·  GPU {Gpu}";
        Hint = $"{Summary}\n{RamInfo}\n{GpuInfo}  ·  {Updated}";
        if (!Open)
        {
            Status = data.Count.HasValue ? $"{data.Count} 个进程" : "进程";
            return;
        }
        if (data.Processes is null)
        {
            ClearProcesses("进程不可用", "暂时无法读取进程列表");
            return;
        }
        all = data.Processes;
        Refresh();
    }

    private static string Format(double? value, bool warming) =>
        value.HasValue ? $"{value:0}%" : warming ? "…" : "—";

    partial void OnOpenChanged(bool value)
    {
        if (!value)
        {
            Paused = false;
            ClearProcesses("正在采样", "正在读取进程…");
            Search = "";
        }
    }

    private void ClearProcesses(string status, string hint)
    {
        all = null;
        Rows = [];
        Subtotal = "";
        Status = status;
        Empty = hint;
    }

    partial void OnPausedChanged(bool value) => PauseLabel = value ? "继续" : "暂停";
    partial void OnSearchChanged(string value) => Refresh();

    [RelayCommand]
    private void SortBy(string column)
    {
        descending = sort == column ? !descending : column != "name";
        sort = column;
        string Header(string key, string title) => sort == key ? title + (descending ? " ↓" : " ↑") : title;
        ProcessHeader = Header("name", "进程");
        CpuHeader = Header("cpu", "CPU");
        RamHeader = Header("ram", "内存");
        GpuHeader = Header("gpu", "GPU");
        Refresh();
    }

    private void Refresh()
    {
        if (!Open || all is null) return;
        string query = Search.Trim();
        bool exact = query.StartsWith("pid:", StringComparison.OrdinalIgnoreCase);
        int pid = -1;
        if (exact && !int.TryParse(query.AsSpan(4).Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out pid)) pid = -1;
        var matches = all.Where(p => exact ? pid >= 0 && p.Pid == pid :
            query.Length == 0 || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString().Contains(query, StringComparison.Ordinal));
        double? Value(ProcessRow p) => sort switch { "ram" => p.Bytes, "gpu" => p.Gpu, _ => p.Cpu };
        var ordered = sort == "name"
            ? (descending ? matches.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase)
                          : matches.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            : matches.OrderBy(p => Value(p) is null).ThenBy(p => descending ? -Value(p) : Value(p));
        Rows = ordered.ThenBy(p => p.Pid).ToArray();
        Status = query.Length == 0 ? $"{all.Length} 个进程" : $"{Rows.Length} / {all.Length}";
        Empty = exact && pid < 0 ? "请输入 pid: 加数字" :
            Rows.Length == 0 ? "没有匹配的进程" : "";
        Subtotal = query.Length > 0 && Rows.Length > 0 ? Summarize(Rows) : "";
    }

    private static string Summarize(ProcessRow[] rows)
    {
        // A missing sample is unknown. Report the known part with an explicit marker.
        int cpus = 0, sets = 0;
        double cpu = 0, bytes = 0;
        foreach (var row in rows)
        {
            if (row.Cpu is { } load) { cpu += load; cpus++; }
            if (row.Bytes is { } size) { bytes += size; sets++; }
        }
        string Part(int known, string value) => known == 0 ? "—" : known < rows.Length ? value + "(部分)" : value;
        string memory = bytes >= 1073741824d ? $"{bytes / 1073741824d:0.00} G" : $"{bytes / 1048576d:0.0} M";
        return $"{rows.Length} 项 · CPU {Part(cpus, $"{cpu:0.0}%")} · 工作集 {Part(sets, memory)}";
    }
}
