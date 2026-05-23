#if DEBUG
using System.Diagnostics;
using System.Text;

namespace AutoClicker.Services;

/// <summary>
/// Lightweight performance-measurement aggregator - compiled only in the DEBUG
/// configuration. It collects the timings of named steps and prints a summary every
/// <see cref="ReportIntervalMs"/> ms so the log is not flooded with one entry per scan frame.
///
/// Usage:
///     using (PerfLogger.Step("BitBlt")) { ... measured code ... }
///
/// In the Release configuration the entire class disappears. To get rid of the loggers
/// entirely, simply remove the "#if DEBUG ... #endif" blocks at the call sites - without
/// them the code behaves exactly the same, just without measurements.
/// </summary>
internal static class PerfLogger
{
    /// <summary>How often, in milliseconds, the aggregated summary is printed.</summary>
    private const int ReportIntervalMs = 1000;

    private sealed class Stat
    {
        public long Count;
        public double TotalMs;
        public double MaxMs;
    }

    private static readonly Lock SyncRoot = new();
    private static readonly Dictionary<string, Stat> Stats = new();
    private static readonly Stopwatch ReportClock = Stopwatch.StartNew();

    /// <summary>
    /// Starts a named-step measurement. The returned handle should be disposed (preferably
    /// via <c>using</c>) - disposal ends the measurement and records the result.
    /// </summary>
    public static Measure Step(string name) => new(name);

    public readonly struct Measure : IDisposable
    {
        private readonly string _name;
        private readonly long _startTimestamp;

        public Measure(string name)
        {
            _name = name;
            _startTimestamp = Stopwatch.GetTimestamp();
        }

        public void Dispose()
            => Record(_name, Stopwatch.GetElapsedTime(_startTimestamp).TotalMilliseconds);
    }

    private static void Record(string name, double elapsedMs)
    {
        lock (SyncRoot)
        {
            if (!Stats.TryGetValue(name, out Stat? stat))
            {
                stat = new Stat();
                Stats[name] = stat;
            }

            stat.Count++;
            stat.TotalMs += elapsedMs;
            if (elapsedMs > stat.MaxMs)
            {
                stat.MaxMs = elapsedMs;
            }

            if (ReportClock.ElapsedMilliseconds >= ReportIntervalMs)
            {
                Report();
                Stats.Clear();
                ReportClock.Restart();
            }
        }
    }

    /// <summary>
    /// Prints steps sorted by total time, descending - the bottleneck lands at the top.
    /// </summary>
    private static void Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[PERF] step times (last second, sorted by total):");

        foreach (var (name, stat) in Stats.OrderByDescending(kv => kv.Value.TotalMs))
        {
            double avgMs = stat.Count > 0 ? stat.TotalMs / stat.Count : 0;
            sb.AppendLine(
                $"  {name,-16} n={stat.Count,-6} avg={avgMs,8:F3} ms  max={stat.MaxMs,8:F3} ms  total={stat.TotalMs,9:F2} ms");
        }

        Debug.Write(sb.ToString());
    }
}
#endif
