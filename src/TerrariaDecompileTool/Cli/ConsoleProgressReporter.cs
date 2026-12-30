using Spectre.Console;
using TerrariaDecompileTool.Core;

namespace TerrariaDecompileTool.Cli;

internal sealed class PlainConsoleProgressReporter : IProgressReporter
{
    private readonly object sync = new();
    private int total;
    private int current;
    private int lastReportedBucket = -1;

    public void ReportStatus(string message)
    {
        Console.WriteLine(message);
    }

    public void SetTotal(int total)
    {
        lock (sync)
        {
            this.total = total;
            current = 0;
            lastReportedBucket = -1;
        }
    }

    public void Increment(string? status = null)
    {
        lock (sync)
        {
            current++;
            if (total <= 0)
                return;

            int percent = (int)((long)current * 100 / total);
            int bucket = percent / 10;
            if (bucket > lastReportedBucket || current == total)
            {
                lastReportedBucket = bucket;
                Console.WriteLine($"[{percent,3}%] {current}/{total}");
            }
        }
    }

    public void Warn(string message)
    {
        Console.Error.WriteLine($"Warning: {message}");
    }
}

internal sealed class SpectreProgressReporter : IProgressReporter
{
    private readonly ProgressTask task;
    private readonly List<string> warnings = [];
    private readonly object warnLock = new();

    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (warnLock)
                return warnings.ToArray();
        }
    }

    public SpectreProgressReporter(ProgressTask task)
    {
        this.task = task;
    }

    public void ReportStatus(string message)
    {
        task.Description = Markup.Escape(message);
    }

    public void SetTotal(int total)
    {
        task.MaxValue = Math.Max(1, total);
        task.Value = 0;
    }

    public void Increment(string? status = null)
    {
        task.Increment(1);
    }

    public void Warn(string message)
    {
        lock (warnLock)
            warnings.Add(message);
    }
}
