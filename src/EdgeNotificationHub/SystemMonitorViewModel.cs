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

    private ProcessRow[] all = [];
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
        all = data.Processes ?? [];
        Refresh();
        if (data.Processes is null)
            Empty = "暂时无法读取进程列表";
    }

    private static string Format(double? value, bool warming) =>
        value.HasValue ? $"{value:0}%" : warming ? "…" : "—";

    partial void OnOpenChanged(bool value)
    {
        if (!value)
        {
            Paused = false;
            all = Rows = [];
            Empty = "正在读取进程…";
            Search = "";
        }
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
        if (!Open) return;
        string query = Search.Trim();
        var matches = all.Where(p => query.Length == 0 || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || p.Pid.ToString().Contains(query, StringComparison.Ordinal));
        double? Value(ProcessRow p) => sort switch { "ram" => p.Bytes, "gpu" => p.Gpu, _ => p.Cpu };
        var ordered = sort == "name"
            ? (descending ? matches.OrderByDescending(p => p.Name, StringComparer.OrdinalIgnoreCase)
                          : matches.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            : matches.OrderBy(p => Value(p) is null).ThenBy(p => descending ? -Value(p) : Value(p));
        Rows = ordered.ThenBy(p => p.Pid).ToArray();
        Status = query.Length == 0 ? $"{all.Length} 个进程" : $"{Rows.Length} / {all.Length}";
        Empty = Rows.Length == 0 ? "没有匹配的进程" : "";
    }
}
