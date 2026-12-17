using System.IO.Compression;
using System.Text.Json;

namespace PC_Backup2.Services;

/// <summary>
/// 백업 파일 자체에 출처·범위·내용 해시(manifest)를 보관하고 읽고 검증한다.
/// 파일명은 기존 PC_BackUp 과 같아 이전 프로그램이 만든 백업도 그대로 읽는다.
/// </summary>
public static class BackupManifestService
{
    public const string FileName = ".pcbackup-manifest.json";
    private const int MaximumManifestBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string Normalize(string path) => path.Replace('\\', '/');

    public static byte[] Serialize(BackupManifest manifest)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
        if (json.Length > MaximumManifestBytes) throw new InvalidDataException("백업 메타데이터 크기 제한을 초과했습니다.");
        return json;
    }

    public static BackupManifest? Read(string backup)
    {
        PathSafety.EnsureNoReparsePoints(backup);
        if (Directory.Exists(backup))
        {
            var file = Path.Combine(backup, FileName);
            if (!File.Exists(file)) return null;
            PathSafety.EnsureNoReparsePoints(file);
            using var stream = File.OpenRead(file);
            return Deserialize(stream, stream.Length);
        }

        using var archive = ZipFile.OpenRead(backup);
        var entries = archive.Entries.Where(entry => Normalize(entry.FullName).Equals(FileName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (entries.Count == 0) return null;
        if (entries.Count != 1) throw new InvalidDataException("백업 메타데이터가 중복되었습니다.");
        using var input = entries[0].Open();
        return Deserialize(input, entries[0].Length);
    }

    private static BackupManifest Deserialize(Stream stream, long length)
    {
        if (length > MaximumManifestBytes) throw new InvalidDataException("백업 메타데이터 크기 제한을 초과했습니다.");
        using var bounded = new MemoryStream();
        FileTransfer.Copy(stream, bounded, CancellationToken.None, maximum: MaximumManifestBytes);
        bounded.Position = 0;
        var manifest = JsonSerializer.Deserialize<BackupManifest>(bounded) ?? throw new InvalidDataException("백업 메타데이터가 비어 있습니다.");
        if (manifest.Version != 1 || !manifest.Complete || string.IsNullOrWhiteSpace(manifest.BackupId) ||
            string.IsNullOrWhiteSpace(manifest.SourceRoot) || manifest.Files is null || manifest.SelectedFolders is null || manifest.Files.Count == 0)
            throw new InvalidDataException("백업 메타데이터 버전·완료 상태·파일 목록이 올바르지 않습니다.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Files)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Path) || Path.IsPathRooted(item.Path) ||
                Normalize(item.Path).Split('/').Any(part => part is ".." or "." or "") ||
                item.Path.Contains(':') || item.Length < 0 || item.Sha256 is null || item.Sha256.Length != 64 ||
                !seen.Add(Normalize(item.Path)) || Normalize(item.Path).Equals(FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("백업 메타데이터의 파일 경로·해시가 올바르지 않습니다.");
        }
        return manifest;
    }

    /// <summary>예외를 던지지 않고 (manifest, 오류 문구)를 돌려준다. 카탈로그 목록 작성용.</summary>
    public static (BackupManifest? Manifest, string Error) Inspect(string backup)
    {
        try { return (Read(backup), string.Empty); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        { return (null, exception.Message); }
    }

    public static Dictionary<string, BackupManifestFile> ToLookup(BackupManifest manifest) =>
        manifest.Files.ToDictionary(item => Normalize(item.Path), StringComparer.OrdinalIgnoreCase);

    /// <summary>백업 안의 모든 파일을 읽어 manifest 의 파일 수·길이·SHA-256 과 대조한다. 어긋나면 InvalidDataException.</summary>
    public static void Verify(string backup, BackupManifest manifest, CancellationToken token, IProgress<int>? progress = null)
    {
        var expected = ToLookup(manifest);
        using var session = ArchiveSession.Open(backup);
        if (session.RelativePaths.Count > ZipExtraction.MaximumEntries || session.TotalBytes > ZipExtraction.MaximumBytes)
            throw new InvalidDataException("ZIP 검증 자원 제한을 초과했습니다.");
        if (session.RelativePaths.Count != expected.Count) throw new InvalidDataException("백업 파일 수가 메타데이터와 다릅니다.");

        var total = Math.Max(1, expected.Values.Sum(item => item.Length));
        long processed = 0;
        foreach (var relative in session.RelativePaths)
        {
            token.ThrowIfCancellationRequested();
            if (!expected.TryGetValue(relative, out var item) || item.Length != session.GetLength(relative))
                throw new InvalidDataException(string.Format("백업 검증 실패: {0}", relative));
            using var stream = session.OpenRead(relative);
            var hash = FileTransfer.Hash(stream, token, count =>
            {
                processed += count;
                progress?.Report((int)Math.Min(100, processed * 100d / total));
            });
            if (!string.Equals(item.Sha256, hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(string.Format("백업 검증 실패(해시 불일치): {0}", relative));
        }
        progress?.Report(100);
    }

    /// <summary>
    /// 복원/적용 전에 백업의 출처(원본 경로·프로젝트명)가 현재 설정과 같은지 확인한다.
    /// manifest 가 없는 구버전 백업은 출처를 확인할 수 없으므로 null 을 돌려주고 호환한다.
    /// </summary>
    public static BackupManifest? ValidateOrigin(BackupRecord record, AppSettings settings)
    {
        var manifest = record.Manifest ?? Read(record.FullPath);
        if (manifest is null) return null;
        var recordedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(manifest.SourceRoot));
        var currentRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.GetSourceRoot()));
        if (!string.Equals(recordedRoot, currentRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(manifest.ProjectName, settings.TargetProjectName, StringComparison.Ordinal))
            throw new InvalidDataException(string.Format(
                "백업 출처와 현재 프로젝트·원본 경로가 다릅니다.\n백업: {0} ({1})\n현재: {2} ({3})",
                manifest.ProjectName, recordedRoot, settings.TargetProjectName, currentRoot));
        return manifest;
    }
}
