namespace PC_Backup2;

/// <summary>폴더명 유효성 검사, 백업 파일명 접미사 정리, 선별 폴더 일치 판정 공용 헬퍼.</summary>
public static class FileNaming
{
    /// <summary>선별 폴더는 원본 아래의 정규 상대 경로만 허용한다.</summary>
    public static bool IsValidRelativeFolder(string path) => !string.IsNullOrWhiteSpace(path) &&
        !Path.IsPathRooted(path) && path.Split(new[] { '/', '\\' }).All(IsValidFolderName);

    public static bool IsValidFolderName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            return false;

        return name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
               !name.Contains(Path.DirectorySeparatorChar) &&
               !name.Contains(Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// 백업 파일명에 선택적으로 덧붙이는 접미사(예: 프로젝트 이름)를 정리한다.
    /// 통째로 거부하지 않고 Windows 파일명에 쓸 수 없는 문자만 조용히 제거한다.
    /// </summary>
    public static string SanitizeSuffix(string suffix)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new string((suffix ?? string.Empty).Where(c => !invalidChars.Contains(c)).ToArray()).Trim();
        return cleaned is "." or ".." ? string.Empty : cleaned;
    }

    public static string NormalizeSeparators(string path) => path.Replace('\\', '/');
}

/// <summary>상대 경로가 선별 폴더 목록 중 하나의 하위인지 경계 구분자를 포함해 판정한다.</summary>
public static class SelectiveFolderMatch
{
    public static bool IsInsideAnyFolder(string relativePath, IReadOnlyList<string> folderNames)
    {
        if (Path.IsPathRooted(relativePath)) return false;
        var candidate = relativePath.Replace('\\', '/');
        return folderNames.Any(folder => FileNaming.IsValidRelativeFolder(folder) &&
            candidate.StartsWith(string.Format("{0}/", folder.Replace('\\', '/').TrimEnd('/')), StringComparison.OrdinalIgnoreCase));
    }
}
