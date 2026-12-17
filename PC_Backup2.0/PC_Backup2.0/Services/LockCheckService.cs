namespace PC_Backup2.Services;

/// <summary>
/// 백업 전에 다른 프로세스가 쓰기로 잡고 있어 읽을 수 없는 파일을 미리 찾는다.
/// 백업이 한참 진행된 뒤에 실패하는 것보다 시작 전에 어떤 파일이 문제인지 알려주는 편이 낫다.
/// </summary>
public static class LockCheckService
{
    /// <summary>읽기 공유(FileShare.Read)로 열 수 없는 파일 경로를 최대 maxReport 개까지 돌려준다.</summary>
    public static IReadOnlyList<string> FindLockedFiles(IEnumerable<string> files, CancellationToken token, int maxReport = 20)
    {
        var locked = new List<string>();
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                locked.Add(file);
                if (locked.Count >= maxReport) break;
            }
        }
        return locked;
    }
}
