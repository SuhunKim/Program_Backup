namespace PC_Backup2
{

    /// <summary>백업 형태. 기존 PC_BackUp과 같은 값(0/1)을 유지해 manifest JSON이 서로 호환된다.</summary>
    public enum BackupKind
    {
        FullZip,
        SelectiveFolders
    }

    public static class BackupKindExtensions
    {
        public static string ToDisplayName(this BackupKind kind) => kind switch
        {
            BackupKind.FullZip => "전체 ZIP",
            BackupKind.SelectiveFolders => "선별 폴더",
            _ => kind.ToString()
        };
    }

}
