using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckSystem()
    {
        var test = GpuSample.FromEngines([
            ("pid_1_luid_a_phys_0_eng_0_engtype_3D", 50),
            ("pid_1_luid_a_phys_0_eng_1_engtype_Copy", 40),
            ("pid_2_luid_a_phys_0_eng_0_engtype_3D", 30),
            ("pid_3_luid_b_phys_0_eng_0_engtype_3D", 70),
            ("pid_5_luid_b_phys_0_eng_0_engtype_3D", double.NaN),
            ("invalid", 100)]);
        Require(test is { Peak: 80 } && test.ByProcess[1] == 50 && test.ByProcess.Count == 3, "GPU busiest engine per adapter and per PID");
        Require(GpuSample.FromEngines([]) is null, "GPU absence not zero");
        Require(SystemSampler.Utilization(3, 10) == 30 && SystemSampler.Utilization(-1, 10) is null &&
            SystemSampler.Utilization(1, 0) is null && SystemSampler.Utilization(22, 20) == 100, "CPU intervals");
        var vm = new SystemMonitorViewModel { Open = true };
        var data = new SystemSample(25, 50, null, "test", 3,
            [new(47, "app", 20, 1024, 10), new(78, "APP2", 5, 8192, 30),
             new(94, "other", null, 32, null)], false, DateTime.Now);
        vm.Apply(data);
        Require(vm.Gpu == "—" && vm.Rows[0].Pid == 47 && vm.Rows.Last().CpuText == "—", "CPU sort and unavailable");
        vm.SortByCommand.Execute("gpu");
        Require(vm.Rows[0].Pid == 78, "highest GPU first");
        vm.SortByCommand.Execute("gpu");
        Require(vm.Rows[0].Pid == 47 && vm.Rows.Last().Pid == 94, "ascending GPU missing last");
        vm.Search = "App";
        vm.SortByCommand.Execute("ram");
        Require(vm.Rows.Length == 2 && vm.Rows[0].Pid == 78, "name filter and RAM");
        vm.Search = "47";
        Require(vm.Rows.Single().Pid == 47, "PID search");
        vm.Search = "does not exist";
        Require(vm.Rows.Length == 0 && vm.Empty.Length != 0, "empty result");
        vm.Paused = true;
        vm.Apply(data with { Cpu = 70 });
        Require(vm.Cpu == "25%", "pause freezes snapshot");
        vm.Open = false;
        Require(!vm.Paused && vm.Rows.Length == 0 && vm.Search.Length == 0, "clear detail on return");
        Console.WriteLine("PASS synthetic GPU aggregation, CPU bounds, filter, sorting, missing data and pause");

        using var sampler = new SystemSampler();
        var regular = sampler.Read(false);
        Require(regular.Processes == null && regular.Memory is > 0 and <= 100 && regular.Count > 0, "summary only");
        var first = sampler.Read(true);
        Thread.Sleep(1400);
        var next = sampler.Read(true);
        Require(next.Cpu is >= 0 and <= 100 && next.Processes is { Length: > 1 }, "real system and process samples");
        var rows = next.Processes!;
        var self = rows.Single(r => r.Pid == Environment.ProcessId);
        Require(self.Cpu is >= 0 and <= 100 && self.Bytes > 0, "current process CPU and memory");
        Require(rows.All(p => (p.Cpu is null or >= 0 and <= 100) && (p.Gpu is null or >= 0 and <= 100)), "valid process ratios");
        int engines = rows.Count(p => p.Gpu.HasValue);
        Console.WriteLine($"PASS Windows CPU={next.Cpu:F1}% RAM={next.Memory:F1}% Processes={rows.Length} CPU rows={rows.Count(p => p.Cpu.HasValue)} GPU rows={engines}");
        Console.WriteLine(next.Gpu is { } peak ? $"GPU busiest engine={peak:F2}%" : "GPU unavailable");
    }
}
