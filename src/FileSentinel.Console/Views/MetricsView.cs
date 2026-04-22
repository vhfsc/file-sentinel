using Terminal.Gui;
using Microsoft.Extensions.DependencyInjection;
using FileSentinel.Infrastructure.Processing;

namespace FileSentinel.Console.Views;

public class MetricsView : View, IRefreshable
{
    private readonly IServiceProvider _services;
    private readonly TextView _metricsDisplay;

    public MetricsView(IServiceProvider services)
    {
        _services = services;
        Width = Dim.Fill();
        Height = Dim.Fill();

        var frame = new FrameView("Pipeline Processing Metrics (F5 to refresh)")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _metricsDisplay = new TextView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ReadOnly = true,
            WordWrap = true,
            ColorScheme = Colors.Dialog
        };

        frame.Add(_metricsDisplay);
        Add(frame);
        Refresh();
    }

    public void Refresh()
    {
        var metrics = _services.GetRequiredService<PipelineMetrics>();
        var snapshot = metrics.GetSnapshot();

        var sb = new System.Text.StringBuilder();

        // Overview
        sb.AppendLine("╔══════════════════════════════════════════════════════════════╗");
        sb.AppendLine("║                   PIPELINE METRICS OVERVIEW                  ║");
        sb.AppendLine("╚══════════════════════════════════════════════════════════════╝");
        sb.AppendLine();
        sb.AppendLine($"  Total Processed:    {snapshot.TotalProcessed}");
        sb.AppendLine($"  Successful:         {snapshot.TotalSuccess}");
        sb.AppendLine($"  Failed:             {snapshot.TotalFailed}");
        var successRate = snapshot.TotalProcessed > 0
            ? (double)snapshot.TotalSuccess / snapshot.TotalProcessed * 100
            : 0;
        sb.AppendLine($"  Success Rate:       {successRate:F1}%");
        sb.AppendLine($"  Avg Duration:       {FormatDuration(snapshot.AverageDuration)}");
        sb.AppendLine();

        // Step averages
        if (snapshot.StepAverages.Count > 0)
        {
            sb.AppendLine("┌──────────────────────────────────────────────────────────────┐");
            sb.AppendLine("│  AVERAGE TIME PER STEP                                       │");
            sb.AppendLine("├────────────────────┬─────────────┬─────────────────────────────┤");

            var totalMs = snapshot.StepAverages.Values.Sum(ts => ts.TotalMilliseconds);
            foreach (var (step, time) in snapshot.StepAverages.OrderBy(kv => kv.Key))
            {
                var pct = totalMs > 0 ? time.TotalMilliseconds / totalMs * 100 : 0;
                var bar = new string('█', (int)(pct / 3));
                sb.AppendLine($"│  {step,-16} │ {FormatDuration(time),-11} │ {bar,-29} │");
            }
            sb.AppendLine("└────────────────────┴─────────────┴─────────────────────────────┘");
            sb.AppendLine();
        }

        // Type distribution
        if (snapshot.TypeDistribution.Count > 0)
        {
            sb.AppendLine("┌──────────────────────────────────────────────────────────────┐");
            sb.AppendLine("│  DOCUMENT TYPE DISTRIBUTION                                   │");
            sb.AppendLine("├────────────────────┬──────┬─────────────────────────────────────┤");

            var maxCount = snapshot.TypeDistribution.Values.Max();
            foreach (var (type, count) in snapshot.TypeDistribution.OrderByDescending(kv => kv.Value))
            {
                var bar = new string('█', (int)((double)count / maxCount * 25));
                sb.AppendLine($"│  {type,-16} │ {count,4} │ {bar,-37} │");
            }
            sb.AppendLine("└────────────────────┴──────┴─────────────────────────────────────┘");
            sb.AppendLine();
        }

        // Recent runs
        if (snapshot.RecentRuns.Count > 0)
        {
            sb.AppendLine("┌──────────────────────────────────────────────────────────────┐");
            sb.AppendLine("│  RECENT PROCESSING RUNS                                      │");
            sb.AppendLine("├──────┬────────────────────────┬────────────┬──────────────────┤");
            sb.AppendLine("│ Stat │ File                   │ Type       │ Duration         │");
            sb.AppendLine("├──────┼────────────────────────┼────────────┼──────────────────┤");

            foreach (var run in snapshot.RecentRuns)
            {
                var status = run.Success ? " OK " : "FAIL";
                var fileName = run.FileName.Length > 20 ? run.FileName[..20] + ".." : run.FileName;
                var docType = run.DocumentType.Length > 10 ? run.DocumentType[..10] : run.DocumentType;
                sb.AppendLine($"│ {status} │ {fileName,-22} │ {docType,-10} │ {FormatDuration(run.TotalDuration),-16} │");
            }
            sb.AppendLine("└──────┴────────────────────────┴────────────┴──────────────────┘");
        }

        if (snapshot.TotalProcessed == 0)
        {
            sb.AppendLine();
            sb.AppendLine("  No files have been processed yet.");
            sb.AppendLine("  Drop files in the watch folder to start collecting metrics.");
        }

        _metricsDisplay.Text = sb.ToString();
    }

    private static string FormatDuration(TimeSpan ts)
    {
        if (ts.TotalMinutes >= 1)
            return $"{ts.TotalMinutes:F1}m";
        if (ts.TotalSeconds >= 1)
            return $"{ts.TotalSeconds:F1}s";
        return $"{ts.TotalMilliseconds:F0}ms";
    }
}
