using System.IO.Compression;

namespace PC_Backup2.Services;

/// <summary>
/// 백업(ZIP 파일 또는 구버전 폴더)을 같은 방식으로 열어 파일 목록과 내용 스트림을 제공한다.
/// 상대 경로는 항상 '/' 구분자·대소문자 무시로 다룬다. manifest 파일은 목록에서 제외된다.
/// </summary>
public sealed class ArchiveSession : IDisposable
{
    private readonly ZipArchive? m_oArchive;
    private readonly Dictionary<string, ZipArchiveEntry> m_oZipEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> m_oFolderFiles = new(StringComparer.OrdinalIgnoreCase);

    private ArchiveSession(string path)
    {
        PathSafety.EnsureNoReparsePoints(path);
        if (Directory.Exists(path))
        {
            foreach (var file in PathSafety.EnumerateFiles(path))
            {
                var relative = BackupManifestService.Normalize(Path.GetRelativePath(path, file));
                if (relative.Equals(BackupManifestService.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!m_oFolderFiles.TryAdd(relative, file)) throw new InvalidDataException("백업 폴더에 중복 항목이 있습니다.");
            }
            return;
        }

        m_oArchive = ZipFile.OpenRead(path);
        foreach (var entry in m_oArchive.Entries)
        {
            var name = BackupManifestService.Normalize(entry.FullName);
            if (name.EndsWith('/')) continue;
            if (name.Equals(BackupManifestService.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!m_oZipEntries.TryAdd(name, entry)) throw new InvalidDataException("중복 ZIP 항목입니다.");
        }
    }

    public static ArchiveSession Open(string path) => new(path);

    public IReadOnlyCollection<string> RelativePaths =>
        m_oArchive is null ? m_oFolderFiles.Keys : m_oZipEntries.Keys;

    public bool Contains(string relative) =>
        m_oArchive is null ? m_oFolderFiles.ContainsKey(BackupManifestService.Normalize(relative))
                           : m_oZipEntries.ContainsKey(BackupManifestService.Normalize(relative));

    public long GetLength(string relative)
    {
        var key = BackupManifestService.Normalize(relative);
        return m_oArchive is null ? new FileInfo(m_oFolderFiles[key]).Length : m_oZipEntries[key].Length;
    }

    public long TotalBytes => RelativePaths.Sum(GetLength);

    public Stream OpenRead(string relative)
    {
        var key = BackupManifestService.Normalize(relative);
        return m_oArchive is null ? File.OpenRead(m_oFolderFiles[key]) : m_oZipEntries[key].Open();
    }

    /// <summary>작은 파일(설정 파일 등)을 통째로 읽는다. maximum 을 넘으면 InvalidDataException.</summary>
    public byte[] ReadBytes(string relative, long maximum)
    {
        if (!Contains(relative)) throw new FileNotFoundException(relative);
        if (GetLength(relative) > maximum) throw new InvalidDataException("파일 크기 제한을 초과했습니다.");
        using var input = OpenRead(relative);
        using var output = new MemoryStream();
        FileTransfer.Copy(input, output, CancellationToken.None, maximum: maximum);
        return output.ToArray();
    }

    public void Dispose() => m_oArchive?.Dispose();
}
