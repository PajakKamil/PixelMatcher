#if DEBUG
using System.Diagnostics;
using System.Text;

namespace AutoClicker.Services;

/// <summary>
/// Lekki agregator pomiarow wydajnosci - kompilowany wylacznie w konfiguracji DEBUG.
/// Zbiera czasy nazwanych krokow i co <see cref="ReportIntervalMs"/> ms wypisuje
/// podsumowanie, zeby nie zalewac logu osobnym wpisem przy kazdej klatce skanu.
///
/// Uzycie:
///     using (PerfLogger.Step("BitBlt")) { ... mierzony kod ... }
///
/// W konfiguracji Release cala klasa znika. Aby calkowicie pozbyc sie loggerow,
/// wystarczy usunac bloki "#if DEBUG ... #endif" w miejscach wywolan - bez nich
/// kod dziala dokladnie tak samo, tylko bez pomiarow.
/// </summary>
internal static class PerfLogger
{
    /// <summary>Co ile milisekund wypisywane jest zbiorcze podsumowanie.</summary>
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
    /// Rozpoczyna pomiar nazwanego kroku. Zwrocony uchwyt nalezy zwolnic (najlepiej
    /// przez <c>using</c>) - moment zwolnienia konczy pomiar i zapisuje wynik.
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
    /// Wypisuje kroki posortowane wg lacznego czasu malejaco - waskie gardlo lada na gorze.
    /// </summary>
    private static void Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine("[PERF] czasy krokow (ostatnia sekunda, sortowane wg sumy):");

        foreach (var (name, stat) in Stats.OrderByDescending(kv => kv.Value.TotalMs))
        {
            double avgMs = stat.Count > 0 ? stat.TotalMs / stat.Count : 0;
            sb.AppendLine(
                $"  {name,-16} n={stat.Count,-6} avg={avgMs,8:F3} ms  max={stat.MaxMs,8:F3} ms  suma={stat.TotalMs,9:F2} ms");
        }

        Debug.Write(sb.ToString());
    }
}
#endif
