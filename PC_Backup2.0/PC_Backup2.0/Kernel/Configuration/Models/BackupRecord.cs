namespace PC_Backup2
{

    /// <summary>백업 폴더 안의 백업 하나. 파일 시스템이 원본 데이터이므로 DB 없이 목록을 다시 만들 수 있다.</summary>
    public sealed class BackupRecord
    {
        public required DateTime CreatedAt { get; init; }
        public required BackupKind Kind { get; init; }
        public required string FullPath { get; init; }
        public required string FileName { get; init; }
        public long SizeBytes { get; init; }
        public BackupManifest? Manifest { get; init; }
        public string MetadataError { get; init; } = string.Empty;

        /// <summary>구버전(폴더 복사) 선별 백업 여부.</summary>
        public bool IsFolder => Directory.Exists(FullPath);

        /// <summary>복원 직전에 자동 생성된 안전 백업 여부(파일명에 autosafety 표식).</summary>
        public bool IsSafetyBackup => FileName.Contains("autosafety", StringComparison.OrdinalIgnoreCase);

        public string TimeText => CreatedAt.ToString("HH:mm:ss");
        public string DateTimeText => CreatedAt.ToString("yyyy-MM-dd HH:mm");
        public string KindText => Kind.ToDisplayName();
        public string SizeText => SizeBytes < 0 ? "용량 미확인" : ByteFormat.Format(SizeBytes);
        public int FileCount => Manifest?.Files.Count ?? 0;

        public string VerificationText => MetadataError.Length > 0
            ? "메타데이터 오류"
            : Manifest is null ? "구버전 · 검증 미확인" : "SHA-256 검증 정보 있음";

        public override string ToString() =>
            string.Format("{0:yyyy-MM-dd HH:mm:ss}  |  {1}  |  {2}", CreatedAt, KindText, FileName);
    }

    /// <summary>바이트 수를 사람이 읽는 단위로 바꾸는 공용 포맷터.</summary>
    public static class ByteFormat
    {
        public static string Format(long bytes) => bytes switch
        {
            >= 1024L * 1024L * 1024L => string.Format("{0:N1} GB", bytes / (1024d * 1024d * 1024d)),
            >= 1024L * 1024L => string.Format("{0:N1} MB", bytes / (1024d * 1024d)),
            >= 1024L => string.Format("{0:N1} KB", bytes / 1024d),
            _ => string.Format("{0:N0} B", bytes)
        };
    }

    /// <summary>백업 파일 안에 함께 보관되는 출처·범위·내용 해시. 기존 PC_BackUp 의 manifest 와 JSON 이 호환된다.</summary>
    public sealed class BackupManifest
    {
        public int Version { get; set; } = 1;
        public string BackupId { get; set; } = Guid.NewGuid().ToString("N");
        public string ProjectName { get; set; } = string.Empty;
        public string SourceRoot { get; set; } = string.Empty;
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public BackupKind Kind { get; set; }
        public List<string> SelectedFolders { get; set; } = new();
        public bool Complete { get; set; }
        public List<BackupManifestFile> Files { get; set; } = new();
    }

    public sealed class BackupManifestFile
    {
        public string Path { get; set; } = string.Empty;
        public long Length { get; set; }
        public string Sha256 { get; set; } = string.Empty;
    }

}
