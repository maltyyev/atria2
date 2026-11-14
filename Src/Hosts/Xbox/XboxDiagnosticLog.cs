using System.Text;
using System.Globalization;
using Windows.Storage;

namespace Atria.Hosts.Xbox;

/// <summary>
/// Appends ordered startup and lifecycle records with process and thread context.
/// It falls back to the process temporary directory when the app-local folder is unavailable.
/// </summary>
internal static class XboxDiagnosticLog
{
    private static readonly object Sync = new();
    private static long sequence;

    public static void Write(string message)
    {
        lock (Sync)
        {
            string line = FormatLine(message);

            try
            {
                string localPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "xbox-probe.log");
                File.AppendAllText(localPath, line, new UTF8Encoding(false));
                return;
            }
            catch (Exception localError)
            {
                WriteFallback(line, localError);
            }
        }
    }

    /// <summary>Records failures before WinRT COM initialization without calling a WinRT API.</summary>
    public static void WriteBeforeWinRt(string message)
    {
        lock (Sync)
            WriteFallback(FormatLine(message), null);
    }

    /// <summary>Runs one logged startup step and preserves the action's original exception instance.</summary>
    public static void RunStep(string name, Action action, Action<string> log)
    {
        log($"BEGIN {name}.");
        try
        {
            action();
            log($"DONE {name}.");
        }
        catch (Exception error)
        {
            log($"FAILED {name}; rethrowing original exception: {error}");
            throw;
        }
    }

    /// <summary>Checks ordering, thread context, fallback output, and step exception preservation in isolation.</summary>
    public static string RunSelfTest(string directory)
    {
        string logPath = Path.Combine(directory, "diagnostic-log-self-test.txt");
        string fallbackPath = Path.Combine(directory, "diagnostic-log-fallback-self-test.txt");
        Exception fallbackCause = new IOException("self-test app-local write failure");
        lock (Sync)
        {
            File.AppendAllText(logPath, FormatLine("diagnostic self-test first record"), new UTF8Encoding(false));
            File.AppendAllText(logPath, FormatLine("diagnostic self-test second record"), new UTF8Encoding(false));
            WriteFallbackToPath(fallbackPath, FormatLine("diagnostic self-test fallback record"), fallbackCause);
        }

        string[] records = File.ReadAllLines(logPath, Encoding.UTF8);
        if (records.Length != 2
            || ReadSequence(records[0]) >= ReadSequence(records[1])
            || records.Any(record => !record.Contains("pid=", StringComparison.Ordinal)
                || !record.Contains("thread=", StringComparison.Ordinal)
                || !record.Contains("apartment=", StringComparison.Ordinal))
            || !records[0].Contains("first record", StringComparison.Ordinal)
            || !records[1].Contains("second record", StringComparison.Ordinal))
            throw new InvalidDataException("The diagnostic log self-test found unordered or incomplete context records.");

        string fallback = File.ReadAllText(fallbackPath, Encoding.UTF8);
        if (!fallback.Contains(fallbackPath, StringComparison.Ordinal)
            || !fallback.Contains("IOException: self-test app-local write failure", StringComparison.Ordinal))
            throw new InvalidDataException("The diagnostic fallback did not record its path and primary write error.");

        string blockingFile = Path.Combine(directory, "diagnostic-fallback-blocker");
        File.WriteAllText(blockingFile, "file blocks a directory");
        WriteFallbackToPath(Path.Combine(blockingFile, "invalid.log"), FormatLine("invalid destination self-test"), fallbackCause);

        var stepRecords = new List<string>();
        var original = new InvalidOperationException("self-test original step exception");
        Exception? observed = null;
        try
        {
            RunStep("diagnostic self-test throwing step", () => throw original, stepRecords.Add);
        }
        catch (Exception error)
        {
            observed = error;
        }

        if (!ReferenceEquals(original, observed)
            || stepRecords.Count != 2
            || !stepRecords[0].StartsWith("BEGIN ", StringComparison.Ordinal)
            || !stepRecords[1].Contains(original.GetType().FullName!, StringComparison.Ordinal)
            || !stepRecords[1].Contains(original.Message, StringComparison.Ordinal))
            throw new InvalidDataException("The logged startup step did not preserve the original exception and details.");

        return $"ordered context records; fallback path/error; invalid fallback tolerated; original step exception preserved; sequence {ReadSequence(records[0])}->{ReadSequence(records[1])}";
    }

    private static string FormatLine(string message)
    {
        long currentSequence = ++sequence;
        string threadContext = $"pid={Environment.ProcessId}; thread={Environment.CurrentManagedThreadId}; apartment={Thread.CurrentThread.GetApartmentState()}";
        return $"{DateTimeOffset.Now:O} seq={currentSequence:D5} {threadContext} {message}{Environment.NewLine}";
    }

    private static void WriteFallback(string line, Exception? localError)
    {
        try
        {
            string fallbackFolder = Path.Combine(Path.GetTempPath(), "AtriaXboxProbe");
            string fallbackPath = Path.Combine(fallbackFolder, "xbox-probe-startup.log");
            WriteFallbackToPath(fallbackPath, line, localError);
        }
        catch (Exception)
        {
            // Temp path discovery can fail too; never replace the startup exception with a logging error.
        }
    }

    private static void WriteFallbackToPath(string fallbackPath, string line, Exception? localError)
    {
        try
        {
            string? fallbackFolder = Path.GetDirectoryName(fallbackPath);
            if (!string.IsNullOrEmpty(fallbackFolder))
                Directory.CreateDirectory(fallbackFolder);
            string reason = localError is null ? string.Empty :
                $" localLogError={localError.GetType().Name}: {localError.Message}";
            string fallbackLine = line.TrimEnd('\r', '\n') + $" fallbackPath={fallbackPath}{reason}{Environment.NewLine}";
            File.AppendAllText(fallbackPath, fallbackLine, new UTF8Encoding(false));
        }
        catch (Exception)
        {
            // Diagnostics must never replace the startup or callback exception being recorded.
        }
    }

    private static long ReadSequence(string record)
    {
        const string marker = "seq=";
        int start = record.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
            throw new InvalidDataException("A diagnostic record is missing its sequence number.");
        start += marker.Length;
        int end = record.IndexOf(' ', start);
        if (end < 0 || !long.TryParse(record.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            throw new InvalidDataException("A diagnostic sequence number is invalid.");
        return value;
    }
}
