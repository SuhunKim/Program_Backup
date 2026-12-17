using System.Security.Cryptography;

namespace PC_Backup2;

/// <summary>단일 대용량 파일도 버퍼마다 취소·바이트 진행·상한을 확인하는 복사/해시 도우미.</summary>
public static class FileTransfer
{
    public const int BufferSize = 81920;

    public static long Copy(Stream input, Stream output, CancellationToken token, Action<long>? report = null, long maximum = long.MaxValue)
    {
        var buffer = new byte[BufferSize];
        long total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            if (count > maximum - total) throw new InvalidDataException("파일 처리 크기 제한을 초과했습니다.");
            output.Write(buffer, 0, count);
            total += count;
            report?.Invoke(count);
        }
        token.ThrowIfCancellationRequested();
        return total;
    }

    /// <summary>복사하면서 SHA-256 을 함께 계산한다(원본을 한 번만 읽는다). 해시는 대문자 16진수.</summary>
    public static (long Length, string Sha256) CopyWithHash(Stream input, Stream output, CancellationToken token,
        Action<long>? report = null, long maximum = long.MaxValue)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long total = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var count = input.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            if (count > maximum - total) throw new InvalidDataException("파일 처리 크기 제한을 초과했습니다.");
            output.Write(buffer, 0, count);
            hash.AppendData(buffer, 0, count);
            total += count;
            report?.Invoke(count);
        }
        token.ThrowIfCancellationRequested();
        return (total, Convert.ToHexString(hash.GetHashAndReset()));
    }

    public static string Hash(Stream stream, CancellationToken token, Action<long>? report = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int count;
        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, count);
            report?.Invoke(count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static void CopyFile(string source, string destination, CancellationToken token, Action<long>? report = null)
    {
        PathSafety.EnsureNoReparsePoints(source);
        PathSafety.EnsureNoReparsePoints(destination);
        using var input = File.OpenRead(source);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        Copy(input, output, token, report);
        output.Flush(true);
    }

    /// <summary>두 스트림의 바이트가 정확히 같은지 비교한다(공백·개행·인코딩 차이도 다름으로 본다).</summary>
    public static bool StreamsEqual(Stream left, Stream right, CancellationToken token)
    {
        var leftBuffer = new byte[BufferSize];
        var rightBuffer = new byte[BufferSize];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var leftRead = ReadFully(left, leftBuffer);
            var rightRead = ReadFully(right, rightBuffer);
            if (leftRead != rightRead) return false;
            if (leftRead == 0) return true;
            if (!leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead))) return false;
        }
    }

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var count = stream.Read(buffer, total, buffer.Length - total);
            if (count == 0) break;
            total += count;
        }
        return total;
    }
}
