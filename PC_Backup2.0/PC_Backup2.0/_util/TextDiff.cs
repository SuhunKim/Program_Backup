using System.Text;

namespace PC_Backup2;

/// <summary>
/// 외부 패키지 없이 문자 단위 LCS(최장 공통 부분열)로 두 문자열의 차이를 구한다.
/// 비교 화면에서 "현재"/"백업" 값 중 실제로 다른 부분만 색으로 강조하는 데 쓴다.
/// </summary>
public static class TextDiff
{
    public enum SegmentKind { Equal, RemovedFromLeft, AddedInRight }

    public readonly record struct Segment(string Text, SegmentKind Kind);

    /// <summary>left="현재" 값, right="백업" 값 기준으로 구간을 나눈다.</summary>
    public static IReadOnlyList<Segment> Compute(string? left, string? right)
    {
        left ??= string.Empty;
        right ??= string.Empty;

        // 긴 값의 이차원 행렬 할당을 제한한다. 정확한 값 비교는 이미 서비스에서 수행했다.
        if ((long)(left.Length + 1) * (right.Length + 1) > 1_000_000)
        {
            if (string.Equals(left, right, StringComparison.Ordinal)) return new[] { new Segment(left, SegmentKind.Equal) };
            return new[] { new Segment(left, SegmentKind.RemovedFromLeft), new Segment(right, SegmentKind.AddedInRight) };
        }

        var lengths = new int[left.Length + 1, right.Length + 1];
        for (var i = left.Length - 1; i >= 0; i--)
            for (var j = right.Length - 1; j >= 0; j--)
                lengths[i, j] = left[i] == right[j]
                    ? lengths[i + 1, j + 1] + 1
                    : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

        var segments = new List<Segment>();
        var buffer = new StringBuilder();
        var bufferKind = SegmentKind.Equal;

        void Flush()
        {
            if (buffer.Length == 0) return;
            segments.Add(new Segment(buffer.ToString(), bufferKind));
            buffer.Clear();
        }

        void Append(SegmentKind kind, char character)
        {
            if (buffer.Length > 0 && bufferKind != kind) Flush();
            bufferKind = kind;
            buffer.Append(character);
        }

        var x = 0;
        var y = 0;
        while (x < left.Length && y < right.Length)
        {
            if (left[x] == right[y]) { Append(SegmentKind.Equal, left[x]); x++; y++; }
            else if (lengths[x + 1, y] >= lengths[x, y + 1]) { Append(SegmentKind.RemovedFromLeft, left[x]); x++; }
            else { Append(SegmentKind.AddedInRight, right[y]); y++; }
        }
        while (x < left.Length) { Append(SegmentKind.RemovedFromLeft, left[x]); x++; }
        while (y < right.Length) { Append(SegmentKind.AddedInRight, right[y]); y++; }
        Flush();
        return segments;
    }
}

/// <summary>
/// 줄 단위 diff. 앞뒤 공통 구간을 먼저 걷어낸 뒤 가운데만 LCS 로 비교해 설정 파일처럼 일부 줄만 바뀐 경우 빠르다.
/// 가운데가 너무 크면(곱 400만 초과) 통째로 삭제+추가로 표시한다.
/// </summary>
public static class LineDiff
{
    private const long MaximumCells = 4_000_000;

    /// <summary>current=현재 파일 줄, backup=백업 파일 줄. context 줄만 남기고 나머지 동일 구간은 Skipped 한 줄로 접는다.</summary>
    public static IReadOnlyList<DiffLine> Compute(IReadOnlyList<string> current, IReadOnlyList<string> backup, int context,
        out int addedCount, out int removedCount)
    {
        var prefix = 0;
        while (prefix < current.Count && prefix < backup.Count && current[prefix] == backup[prefix]) prefix++;
        var suffix = 0;
        while (suffix < current.Count - prefix && suffix < backup.Count - prefix &&
               current[current.Count - 1 - suffix] == backup[backup.Count - 1 - suffix]) suffix++;

        var middleCurrent = current.Count - prefix - suffix;
        var middleBackup = backup.Count - prefix - suffix;
        var all = new List<DiffLine>(prefix + suffix + middleCurrent + middleBackup);

        for (var i = 0; i < prefix; i++)
            all.Add(new DiffLine { Kind = DiffLineKind.Equal, CurrentNumber = i + 1, BackupNumber = i + 1, Text = current[i] });

        if ((long)(middleCurrent + 1) * (middleBackup + 1) <= MaximumCells)
        {
            var lengths = new int[middleCurrent + 1, middleBackup + 1];
            for (var i = middleCurrent - 1; i >= 0; i--)
                for (var j = middleBackup - 1; j >= 0; j--)
                    lengths[i, j] = current[prefix + i] == backup[prefix + j]
                        ? lengths[i + 1, j + 1] + 1
                        : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);

            int x = 0, y = 0;
            while (x < middleCurrent && y < middleBackup)
            {
                if (current[prefix + x] == backup[prefix + y])
                {
                    all.Add(new DiffLine { Kind = DiffLineKind.Equal, CurrentNumber = prefix + x + 1, BackupNumber = prefix + y + 1, Text = current[prefix + x] });
                    x++; y++;
                }
                else if (lengths[x + 1, y] >= lengths[x, y + 1])
                {
                    all.Add(new DiffLine { Kind = DiffLineKind.Removed, CurrentNumber = prefix + x + 1, Text = current[prefix + x] });
                    x++;
                }
                else
                {
                    all.Add(new DiffLine { Kind = DiffLineKind.Added, BackupNumber = prefix + y + 1, Text = backup[prefix + y] });
                    y++;
                }
            }
            for (; x < middleCurrent; x++)
                all.Add(new DiffLine { Kind = DiffLineKind.Removed, CurrentNumber = prefix + x + 1, Text = current[prefix + x] });
            for (; y < middleBackup; y++)
                all.Add(new DiffLine { Kind = DiffLineKind.Added, BackupNumber = prefix + y + 1, Text = backup[prefix + y] });
        }
        else
        {
            for (var x = 0; x < middleCurrent; x++)
                all.Add(new DiffLine { Kind = DiffLineKind.Removed, CurrentNumber = prefix + x + 1, Text = current[prefix + x] });
            for (var y = 0; y < middleBackup; y++)
                all.Add(new DiffLine { Kind = DiffLineKind.Added, BackupNumber = prefix + y + 1, Text = backup[prefix + y] });
        }

        for (var i = 0; i < suffix; i++)
        {
            var currentIndex = current.Count - suffix + i;
            var backupIndex = backup.Count - suffix + i;
            all.Add(new DiffLine { Kind = DiffLineKind.Equal, CurrentNumber = currentIndex + 1, BackupNumber = backupIndex + 1, Text = current[currentIndex] });
        }

        addedCount = all.Count(line => line.Kind == DiffLineKind.Added);
        removedCount = all.Count(line => line.Kind == DiffLineKind.Removed);
        return Collapse(all, context);
    }

    /// <summary>변경 줄 앞뒤 context 줄만 남기고 긴 동일 구간을 "… N줄 동일 …" 한 줄로 접는다.</summary>
    private static IReadOnlyList<DiffLine> Collapse(List<DiffLine> all, int context)
    {
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].Kind == DiffLineKind.Equal) continue;
            for (var k = Math.Max(0, i - context); k <= Math.Min(all.Count - 1, i + context); k++) keep[k] = true;
        }

        var result = new List<DiffLine>();
        var index = 0;
        while (index < all.Count)
        {
            if (keep[index]) { result.Add(all[index]); index++; continue; }
            var start = index;
            while (index < all.Count && !keep[index]) index++;
            var count = index - start;
            if (count <= 2) { for (var k = start; k < index; k++) result.Add(all[k]); }
            else result.Add(new DiffLine { Kind = DiffLineKind.Skipped, Text = string.Format("… 동일한 {0}줄 생략 …", count) });
        }
        return result;
    }

    public static string[] SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }
}
