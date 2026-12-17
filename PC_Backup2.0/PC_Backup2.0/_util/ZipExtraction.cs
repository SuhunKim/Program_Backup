using System.IO.Compression;
using System.Security.Cryptography;

namespace PC_Backup2;

/// <summary>
/// ZIP 을 안전하게 해제한다. 경로 이탈·중복·연결 파일·용량·엔트리 수를 사전 검증하고,
/// manifest 가 주어지면 해제하는 바이트의 SHA-256 을 기록과 대조한다(해제와 검증을 한 번의 읽기로 처리).
/// </summary>
public static class ZipExtraction
{
    public const int MaximumEntries = 100_000;
    public const long MaximumBytes = 100L * 1024 * 1024 * 1024;

    /// <summary>
    /// filter 가 있으면 그 조건을 만족하는 상대 경로(구분자 '/')만 해제한다.
    /// expected 가 있으면 해제 대상 파일은 모두 expected 에 있고 길이·해시가 같아야 한다.
    /// 반환값은 실제로 해제한 파일 수이다.
    /// </summary>
    public static int SafeExtractToDirectory(string zipPath, string destinationRoot,
        CancellationToken token = default, IProgress<int>? progress = null,
        Func<string, bool>? filter = null, IReadOnlyDictionary<string, BackupManifestFile>? expected = null)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot));
        PathSafety.EnsureNoReparsePoints(root);
        Directory.CreateDirectory(root);
        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaximumEntries) throw new InvalidDataException("ZIP 항목 수 제한(100,000개)을 초과했습니다.");

        var targets = new List<(ZipArchiveEntry Entry, string Name, string Path)>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Contains(':') ||
                name.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(part => part is "." or ".."))
                throw new InvalidDataException("ZIP 항목의 상대 경로가 올바르지 않습니다.");
            var target = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!target.StartsWith(string.Format("{0}{1}", root, Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || !names.Add(target))
                throw new InvalidDataException("ZIP에 경로 이탈 또는 중복 항목이 있습니다.");
            if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException("ZIP 연결 파일은 허용하지 않습니다.");

            var isDirectory = name.EndsWith('/');
            if (!isDirectory && name.Equals(Services.BackupManifestService.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!isDirectory && filter is not null && !filter(name)) continue;
            if (isDirectory && filter is not null) continue;

            if (entry.Length > MaximumBytes - total) throw new InvalidDataException("ZIP 해제 크기 제한(100GiB)을 초과했습니다.");
            total += entry.Length;
            targets.Add((entry, name, target));
        }

        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        if (drive.AvailableFreeSpace < total + 64L * 1024 * 1024) throw new IOException("ZIP 해제에 필요한 임시 디스크 공간이 부족합니다.");

        long processed = 0;
        var extracted = 0;
        foreach (var item in targets)
        {
            token.ThrowIfCancellationRequested();
            if (item.Name.EndsWith('/')) { Directory.CreateDirectory(item.Path); continue; }

            BackupManifestFile? record = null;
            if (expected is not null && !expected.TryGetValue(item.Name, out record))
                throw new InvalidDataException(string.Format("백업 메타데이터에 없는 파일입니다: {0}", item.Name));

            PathSafety.EnsureNoReparsePoints(item.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(item.Path)!);
            PathSafety.EnsureNoReparsePoints(item.Path);
            using var input = item.Entry.Open();
            using var output = new FileStream(item.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var (length, hash) = FileTransfer.CopyWithHash(input, output, token, count =>
            {
                processed += count;
                progress?.Report((int)Math.Min(100, processed * 100d / Math.Max(1, total)));
            }, item.Entry.Length);
            if (length != item.Entry.Length) throw new InvalidDataException("ZIP 해제 크기가 기록과 다릅니다.");
            if (record is not null &&
                (record.Length != length || !string.Equals(record.Sha256, hash, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(string.Format("백업 검증 실패(내용이 손상되었거나 변조됨): {0}", item.Name));
            extracted++;
        }
        progress?.Report(100);
        return extracted;
    }
}
