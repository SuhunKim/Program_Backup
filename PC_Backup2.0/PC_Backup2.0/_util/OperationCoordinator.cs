using System.Security.Cryptography;
using System.Text;

namespace PC_Backup2.Services;

/// <summary>
/// 같은 경로를 동시에 읽고 쓰는 백업·복원·비교를 프로세스 간 비차단 세마포어로 막는다.
/// 이미 같은 비동기 흐름이 잠근 경로는 다시 잠그지 않고 재사용한다(복원 중 안전 백업 등).
/// </summary>
public sealed class OperationCoordinator : IDisposable
{
    private static int m_iActiveCount;
    private static readonly AsyncLocal<HashSet<string>?> m_oOwnedPaths = new();
    private readonly HashSet<string>? m_oPreviousPaths = m_oOwnedPaths.Value;
    private readonly List<Semaphore> m_oLocks = new();
    private bool m_bDisposed;

    public static bool HasActiveOperations => Volatile.Read(ref m_iActiveCount) > 0;

    public static OperationCoordinator Acquire(params string[] paths)
    {
        var operation = new OperationCoordinator();
        var owned = new HashSet<string>(m_oOwnedPaths.Value ?? new HashSet<string>(), StringComparer.Ordinal);
        try
        {
            foreach (var key in paths.Where(path => !string.IsNullOrWhiteSpace(path))
                         .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).ToUpperInvariant())
                         .Distinct(StringComparer.Ordinal).OrderBy(path => path, StringComparer.Ordinal))
            {
                if (!owned.Add(key)) continue;
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
                var gate = new Semaphore(1, 1, string.Format("Global\\PC_Backup2_{0}", hash));
                if (!gate.WaitOne(0))
                {
                    gate.Dispose();
                    throw new InvalidOperationException("같은 경로에서 다른 백업·복원·비교 작업이 진행 중입니다.");
                }
                operation.m_oLocks.Add(gate);
            }
            m_oOwnedPaths.Value = owned;
            Interlocked.Increment(ref m_iActiveCount);
            return operation;
        }
        catch
        {
            foreach (var gate in operation.m_oLocks) { gate.Release(); gate.Dispose(); }
            throw;
        }
    }

    public void Dispose()
    {
        if (m_bDisposed) return;
        m_bDisposed = true;
        foreach (var gate in m_oLocks) { gate.Release(); gate.Dispose(); }
        m_oOwnedPaths.Value = m_oPreviousPaths;
        Interlocked.Decrement(ref m_iActiveCount);
    }
}
