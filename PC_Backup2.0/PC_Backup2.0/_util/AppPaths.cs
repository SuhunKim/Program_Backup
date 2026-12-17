namespace PC_Backup2;

/// <summary>
/// 프로그램 자신의 데이터 위치(설정·로그·복원 저널·임시 폴더). 기본은 %LOCALAPPDATA%\PC_Backup2.0 이다.
/// 환경 변수 PC_BACKUP2_DATA 또는 DataRootOverride 로 바꿀 수 있어 내부 테스트가 실제 설정을 건드리지 않는다.
/// </summary>
public static class AppPaths
{
    public static string? DataRootOverride { get; set; }

    public static string DataRoot
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(DataRootOverride)) return DataRootOverride;
            var fromEnvironment = Environment.GetEnvironmentVariable("PC_BACKUP2_DATA");
            if (!string.IsNullOrWhiteSpace(fromEnvironment)) return fromEnvironment;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PC_Backup2.0");
        }
    }

    public static string ConfigRoot => Path.Combine(DataRoot, "Config");
    public static string LogRoot => Path.Combine(ConfigRoot, "Logs");
    public static string SettingsFile => Path.Combine(ConfigRoot, "PCBackupSettings.json");
    public static string JournalRoot => Path.Combine(DataRoot, "RestoreTransactions");
    public static string TempRoot => Path.Combine(DataRoot, "Temp");

    /// <summary>작업마다 고유한 임시 폴더 경로(생성은 호출자가 한다).</summary>
    public static string NewTempFolder() => Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
}

/// <summary>"실행 파일이 어느 폴더 밑에 중첩되어 있는지"를 판단하는 공용 경로 탐색 헬퍼.</summary>
public static class ProgramPaths
{
    /// <summary>startDirectory 에서 위로 올라가며 이름이 candidateNames 중 하나와 같은 첫 조상 디렉터리를 찾는다.</summary>
    public static DirectoryInfo? FindAncestorNamed(string startDirectory, IEnumerable<string> candidateNames)
    {
        if (string.IsNullOrWhiteSpace(startDirectory)) return null;

        var names = candidateNames as ICollection<string> ?? candidateNames.ToList();
        if (names.Count == 0) return null;

        var directory = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (directory is not null)
        {
            if (names.Any(name => directory.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return directory;
            directory = directory.Parent;
        }
        return null;
    }
}
