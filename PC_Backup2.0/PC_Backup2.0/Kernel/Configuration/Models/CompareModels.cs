namespace PC_Backup2
{

    public enum FileDiffStatus
    {
        Changed,
        OnlyInBackup,
        OnlyInCurrent
    }

    /// <summary>현재 파일과 백업 파일을 비교한 결과 한 줄(파일 단위).</summary>
    public sealed class FileDifference
    {
        public required string RelativePath { get; init; }
        public required FileDiffStatus Status { get; init; }
        public long CurrentSize { get; init; } = -1;
        public long BackupSize { get; init; } = -1;

        public string StatusText => Status switch
        {
            FileDiffStatus.Changed => "내용 변경",
            FileDiffStatus.OnlyInBackup => "백업에만 있음",
            _ => "현재에만 있음"
        };

        public string CurrentSizeText => CurrentSize < 0 ? "-" : ByteFormat.Format(CurrentSize);
        public string BackupSizeText => BackupSize < 0 ? "-" : ByteFormat.Format(BackupSize);
    }

    public sealed class FileCompareResult
    {
        public IReadOnlyList<FileDifference> Differences { get; init; } = Array.Empty<FileDifference>();
        public bool IsCanceled { get; init; }
        public int ComparedCount { get; init; }
    }

    public enum DiffLineKind
    {
        Equal,
        Removed,
        Added,
        Skipped
    }

    /// <summary>줄 단위 diff 한 줄. Removed 는 현재에만, Added 는 백업에만 있는 줄이다(복원하면 Removed→사라지고 Added→생긴다).</summary>
    public sealed class DiffLine
    {
        public DiffLineKind Kind { get; init; }
        public int CurrentNumber { get; init; }
        public int BackupNumber { get; init; }
        public string Text { get; init; } = string.Empty;

        public string CurrentNumberText => CurrentNumber > 0 ? CurrentNumber.ToString() : string.Empty;
        public string BackupNumberText => BackupNumber > 0 ? BackupNumber.ToString() : string.Empty;
        public string Marker => Kind switch { DiffLineKind.Removed => "-", DiffLineKind.Added => "+", _ => " " };
    }

    public sealed class FilePreview
    {
        public bool IsText { get; init; }
        public string Message { get; init; } = string.Empty;
        public IReadOnlyList<DiffLine> Lines { get; init; } = Array.Empty<DiffLine>();
        public int AddedCount { get; init; }
        public int RemovedCount { get; init; }
    }

    /// <summary>XML 비교 결과 한 건의 성격.</summary>
    public enum XmlDifferenceKind
    {
        /// <summary>양쪽에 파일이 있고 그 안의 특정 설정값(XmlPath)이 다르다.</summary>
        ValueChanged,
        /// <summary>파일이 현재(Source) 쪽에만 있다.</summary>
        ExistsOnlyInCurrent,
        /// <summary>파일이 백업(Destination) 쪽에만 있다.</summary>
        ExistsOnlyInBackup
    }

    public sealed class XmlDifference
    {
        public string? ExpectedCurrentHash { get; set; }
        public string? ExpectedBackupTextHash { get; set; }
        public required XmlDifferenceKind Kind { get; init; }
        public required string RelativeFilePath { get; init; }
        public string XmlPath { get; init; } = string.Empty;
        public string CurrentValue { get; init; } = string.Empty;
        public string BackupValue { get; init; } = string.Empty;

        /// <summary>화면에 보여줄 사람이 읽기 쉬운 XPath(namespace 표기 제거).</summary>
        public string DisplayPath => XmlPathFormat.ToDisplay(XmlPath);
    }

    public static class XmlPathFormat
    {
        /// <summary>"/{ns}Root[1]/{ns}Item[2]" 같은 내부 키에서 빈 namespace 표기 "{}" 를 제거한다.</summary>
        public static string ToDisplay(string xmlPath) => xmlPath.Replace("{}", string.Empty);
    }

    public sealed class LogEntry
    {
        public DateTime Timestamp { get; init; }
        public string Level { get; init; } = "INFO";
        public string Operation { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public string TimestampText => Timestamp.ToString("yyyy-MM-dd HH:mm:ss");
    }

    /// <summary>백업 실행 전 예상치. 화면의 "예상 용량"과 저장 공간 경고에 쓴다.</summary>
    public sealed class BackupEstimate
    {
        public int FileCount { get; init; }
        public long TotalBytes { get; init; }
        public long FreeBytes { get; init; }
        public string Error { get; init; } = string.Empty;
        public bool HasError => Error.Length > 0;
    }

}
