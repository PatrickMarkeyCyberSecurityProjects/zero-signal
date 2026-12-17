using System.Diagnostics;

namespace ZeroSignal;

public sealed record TelemetrySample(float CpuPercent, float MemoryMb, float GpuPercent);

/// <summary>
/// Measures what this app actually costs: CPU, memory and GPU for its own process plus the
/// WebView2 child processes that draw the interface. All values are real OS counters.
/// </summary>
public sealed class Telemetry
{
    private readonly Func<IReadOnlyCollection<int>> _pids;
    private readonly Dictionary<int, TimeSpan> _cpuLast = new();
    private long _lastTick = Stopwatch.GetTimestamp();
    private PerformanceCounterCategory? _gpuCategory;
    private Dictionary<string, CounterSample> _gpuLast = new();
    private bool _gpuUnavailable;
    private float _gpu = -1;
    private int _tick;

    public Telemetry(Func<IReadOnlyCollection<int>> processIds) => _pids = processIds;

    public TelemetrySample Sample()
    {
        var pids = _pids();
        long now = Stopwatch.GetTimestamp();
        double elapsed = (double)(now - _lastTick) / Stopwatch.Frequency;
        _lastTick = now;

        double cpuSeconds = 0; long memory = 0;
        var seen = new HashSet<int>();
        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                TimeSpan total = p.TotalProcessorTime;
                if (_cpuLast.TryGetValue(pid, out var last)) cpuSeconds += (total - last).TotalSeconds;
                _cpuLast[pid] = total;
                memory += p.PrivateMemorySize64;     // private bytes: summing working sets would double-count shared pages
                seen.Add(pid);
            }
            catch { }
        }
        foreach (int gone in _cpuLast.Keys.Where(k => !seen.Contains(k)).ToList()) _cpuLast.Remove(gone);
        float cpu = elapsed > 0 ? (float)(cpuSeconds / elapsed / Environment.ProcessorCount * 100.0) : 0;

        // GPU engine counters are comparatively costly to read, so sample them every third tick.
        if (!_gpuUnavailable && _tick++ % 3 == 0) _gpu = ReadGpu(seen);
        return new TelemetrySample(Math.Max(0, cpu), memory / 1048576f, _gpu);
    }

    private float ReadGpu(HashSet<int> pids)
    {
        try
        {
            _gpuCategory ??= new PerformanceCounterCategory("GPU Engine");
            var data = _gpuCategory.ReadCategory();
            if (!data.Contains("Utilization Percentage")) { _gpuUnavailable = true; return -1; }
            var current = new Dictionary<string, CounterSample>();
            // Utilisation is reported per engine; a process's load is its busiest engine type summed across adapters.
            var perEngine = new Dictionary<string, float>();
            foreach (InstanceData inst in data["Utilization Percentage"].Values)
            {
                string name = inst.InstanceName;                     // pid_1234_luid_..._engtype_3D
                if (!name.StartsWith("pid_")) continue;
                int end = name.IndexOf('_', 4);
                if (end < 0 || !int.TryParse(name.AsSpan(4, end - 4), out int pid) || !pids.Contains(pid)) continue;
                current[name] = inst.Sample;
                if (_gpuLast.TryGetValue(name, out var prev))
                {
                    float v = CounterSample.Calculate(prev, inst.Sample);
                    int e = name.IndexOf("engtype_", StringComparison.Ordinal);
                    string engine = e >= 0 ? name[e..] : "other";
                    perEngine[engine] = perEngine.GetValueOrDefault(engine) + v;
                }
            }
            _gpuLast = current;
            return perEngine.Count == 0 ? 0 : Math.Clamp(perEngine.Values.Max(), 0, 100);
        }
        catch
        {
            _gpuUnavailable = true;
            return -1;
        }
    }
}
