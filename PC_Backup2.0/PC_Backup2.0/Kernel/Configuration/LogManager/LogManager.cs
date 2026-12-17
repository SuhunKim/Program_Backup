using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PC_Backup2.Services;

namespace PC_Backup2;

/// <summary>
/// 援ъ“???묒뾽 寃곌낵? ?꾩껜 ?덉쇅瑜?JSON Lines 濡?蹂댁〈?섍퀬 吏꾨떒 ZIP ???대낫?몃떎.
/// 湲곕줉 ?ㅽ뙣???쇳궎吏 ?딄퀬 LastWriteError 濡??붾㈃???쒕윭?몃떎.
/// </summary>
public sealed class LogManager
{
    private static readonly object m_oWriteLock = new();
    private static string m_sLastWriteError = string.Empty;
    public static string LastWriteError => Volatile.Read(ref m_sLastWriteError);

    private sealed class Event
    {
        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
        public string OperationId { get; set; } = Guid.NewGuid().ToString("N");
        public string Operation { get; set; } = string.Empty;
        public string Level { get; set; } = "INFO";
        public string Status { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string? Exception { get; set; }
        public List<OperationFileError> Errors { get; set; } = new();
    }

    private static string LogDirectory => AppPaths.LogRoot;

    public void LogInfo(string message, string operation = "") => Write(new Event { Operation = operation, Message = message });

    public void LogWarning(string message, string operation = "") => Write(new Event { Operation = operation, Level = "WARN", Message = message });

    public void LogError(string message, Exception? exception = null, string operation = "") =>
        Write(new Event { Operation = operation, Level = "ERROR", Message = message, Exception = exception?.ToString() });

    public void LogResult(string operation, OperationResult result) => Write(new Event
    {
        Operation = operation,
        OperationId = result.OperationId,
        Status = result.Status.ToString(),
        Message = result.Message.Replace("\r", string.Empty).Replace('\n', ' '),
        Exception = result.Exception?.ToString(),
        Errors = result.Errors.ToList(),
        Level = result.Status == OperationStatus.Failed ? "ERROR" : result.Status == OperationStatus.PartialSuccess ? "WARN" : "INFO"
    });

    private static void Write(Event entry)
    {
        try
        {
            lock (m_oWriteLock)
            {
                Directory.CreateDirectory(LogDirectory);
                var file = Path.Combine(LogDirectory, "pcbackup.jsonl");
                if (File.Exists(file) && new FileInfo(file).Length > 5 * 1024 * 1024)
                    File.Move(file, Path.Combine(LogDirectory, "pcbackup.1.jsonl"), true);
                File.AppendAllText(file, string.Format("{0}{1}", JsonSerializer.Serialize(entry), Environment.NewLine), new UTF8Encoding(false));
                Volatile.Write(ref m_sLastWriteError, string.Empty);
            }
        }
        catch (Exception exception) { Volatile.Write(ref m_sLastWriteError, exception.Message); }
    }

    /// <summary>理쒓렐 濡쒓렇瑜?理쒖떊?쒖쑝濡??쎈뒗?? 遺덉셿?꾪븳 留덉?留?以꾩? 嫄대꼫?대떎.</summary>
    public IReadOnlyList<LogEntry> ReadRecent(int maxCount = 300)
    {
        var entries = new List<LogEntry>();
        try
        {
            if (!Directory.Exists(LogDirectory)) return entries;
            foreach (var file in Directory.EnumerateFiles(LogDirectory, "*.jsonl"))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<Event>(line);
                        if (entry is null) continue;
                        var message = string.IsNullOrEmpty(entry.Status)
                            ? entry.Message
                            : string.Format("[{0}] {1}", entry.Status, entry.Message);
                        entries.Add(new LogEntry { Timestamp = entry.TimestampUtc.ToLocalTime(), Level = entry.Level, Operation = entry.Operation, Message = message });
                    }
                    catch (JsonException) { }
                }
            }
        }
        catch (Exception exception) { Volatile.Write(ref m_sLastWriteError, string.Format("濡쒓렇 議고쉶 ?ㅽ뙣: {0}", exception.Message)); }
        return entries.OrderByDescending(entry => entry.Timestamp).Take(Math.Max(0, maxCount)).ToList();
    }

    public void ExportDiagnostics(string destination)
    {
        lock (m_oWriteLock)
        {
            var sources = Directory.Exists(LogDirectory)
                ? Directory.GetFiles(LogDirectory).Where(file => file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)).ToList()
                : new List<string>();
            if (sources.Any(file => string.Equals(Path.GetFullPath(file), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("吏꾨떒 ?뚯씪? 濡쒓렇 ?먮낯怨??ㅻⅨ 寃쎈줈濡???ν븯?몄슂.");
            if (File.Exists(destination)) File.Delete(destination);
            using var archive = ZipFile.Open(destination, ZipArchiveMode.Create);
            foreach (var source in sources)
            {
                var entry = archive.CreateEntry(Path.GetFileName(source));
                using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var output = entry.Open();
                input.CopyTo(output);
            }
            using var writer = new StreamWriter(archive.CreateEntry("runtime.txt").Open(), Encoding.UTF8);
            writer.WriteLine(string.Format("UTC: {0:o}\nOS: {1}\nRuntime: {2}\nDataRoot: {3}\nLastLogError: {4}", DateTime.UtcNow,
                Environment.OSVersion, Environment.Version, AppPaths.DataRoot, LastWriteError));
        }
    }
}

