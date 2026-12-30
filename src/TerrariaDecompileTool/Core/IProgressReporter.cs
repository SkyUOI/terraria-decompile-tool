namespace TerrariaDecompileTool.Core;

public interface IProgressReporter
{
    void ReportStatus(string message);
    void SetTotal(int total);
    void Increment(string? status = null);
    void Warn(string message);
}

public sealed class NullProgressReporter : IProgressReporter
{
    public static readonly NullProgressReporter Instance = new();

    public void ReportStatus(string message) { }
    public void SetTotal(int total) { }
    public void Increment(string? status = null) { }
    public void Warn(string message) { }
}
