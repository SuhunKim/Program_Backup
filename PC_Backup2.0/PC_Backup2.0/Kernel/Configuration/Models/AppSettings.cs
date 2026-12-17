using System.Text.Json;
using System.Text.Json.Serialization;

namespace PC_Backup2
{

    /// <summary>오래된 백업 자동 정리 규칙. 0은 "제한 없음"이며 가장 최근 백업 1개는 항상 보존한다.</summary>
    public sealed class RetentionPolicy
    {
        public bool Enabled { get; set; } = false;
        public int KeepLatestCount { get; set; } = 30;
        public int KeepDays { get; set; } = 0;
    }

    public enum ScheduleFrequency
    {
        Daily,
        Weekly
    }

    /// <summary>Windows 작업 스케줄러에 등록할 예약 백업 설정. 실제 등록은 SchedulerService가 한다.</summary>
    public sealed class ScheduleSettings
    {
        public bool Enabled { get; set; } = false;
        public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;
        public string TimeOfDay { get; set; } = "02:00";
        public List<DayOfWeek> DaysOfWeek { get; set; } = new() { DayOfWeek.Monday };
        public BackupKind Kind { get; set; } = BackupKind.FullZip;
    }

    /// <summary>
    /// 프로그램 설정 전체. Config\PCBackupSettings.json 으로 저장된다.
    /// 컬렉션 속성의 기본값은 JSON 역직렬화가 기존 리스트에 이어붙이지 않도록 신규 인스턴스로 둔다.
    /// </summary>
    public sealed class AppSettings
    {
        public string TargetProjectName { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
        public string SourceRootPath { get; set; } = string.Empty;
        public string BackupRootPath { get; set; } = string.Empty;
        public List<string> SelectiveFolderNames { get; set; } = new();

        public bool AutoBackupBeforeRestore { get; set; } = false;
        public bool CompareBeforeRestore { get; set; } = false;
        public bool RestartAfterRestore { get; set; } = false;
        public bool CheckFileLocksBeforeBackup { get; set; } = true;
        public bool AppendProjectNameToFileName { get; set; } = false;

        public RetentionPolicy Retention { get; set; } = new();
        public ScheduleSettings Schedule { get; set; } = new();

        /// <summary>"Light" 또는 "Dark".</summary>
        public string Theme { get; set; } = "Light";

        private static readonly JsonSerializerOptions CloneOptions = new();

        /// <summary>
        /// 원본 루트를 계산한다. 명시된 경로가 있으면 그것을, 없으면 실행 파일이 선별 폴더(예: _bin) 안에
        /// 중첩된 경우 그 조상의 부모를, 못 찾으면 실행 파일의 직계 부모 폴더를 쓴다.
        /// </summary>
        public string GetSourceRoot()
        {
            if (!string.IsNullOrWhiteSpace(SourceRootPath)) return SourceRootPath;
            var exeDirectory = Path.GetDirectoryName(ExecutablePath);
            if (string.IsNullOrEmpty(exeDirectory)) return string.Empty;

            var ancestor = ProgramPaths.FindAncestorNamed(exeDirectory, SelectiveFolderNames);
            return ancestor?.Parent?.FullName ?? exeDirectory;
        }

        // [Claude - 2026.12.17] 작업 도중 화면 설정 변경과 분리되도록 깊은 복사본을 만든다.
        public AppSettings Snapshot()
        {
            var copy = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, CloneOptions), CloneOptions)
                       ?? new AppSettings();
            copy.SourceRootPath = GetSourceRoot();
            return copy;
        }

        public IReadOnlyList<string> GetSelectiveFolderNames()
        {
            return SelectiveFolderNames
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// requireExecutableExists 를 false 로 주면 실행 파일이 디스크에 실제로 있는지는 검사하지 않는다.
        /// 복원은 실행 파일까지 사라진 상황을 되살리는 기능이라 exe 가 없는 것이 정상일 수 있기 때문이다.
        /// </summary>
        public IReadOnlyList<string> Validate(bool requireExecutableExists = true)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(TargetProjectName))
                errors.Add("타겟 프로젝트 이름을 입력하세요.");
            if (string.IsNullOrWhiteSpace(ExecutablePath) || (requireExecutableExists && !File.Exists(ExecutablePath)))
                errors.Add("유효한 실행 파일 경로를 선택하세요.");
            if (string.IsNullOrWhiteSpace(BackupRootPath))
                errors.Add("백업 저장 경로를 선택하세요.");

            var rawNames = SelectiveFolderNames.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
            if (rawNames.Count == 0)
            {
                errors.Add("선별 백업 폴더를 최소 1개 이상 지정하세요.");
            }
            else
            {
                foreach (var name in rawNames)
                    if (!FileNaming.IsValidRelativeFolder(name.Trim()))
                        errors.Add(string.Format("'{0}' 폴더명이 올바르지 않습니다.", name));

                if (rawNames.Select(name => name.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count() != rawNames.Count)
                    errors.Add("선별 백업 폴더명은 서로 달라야 합니다.");
            }

            try
            {
                var root = GetSourceRoot();
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
                    string.IsNullOrWhiteSpace(ExecutablePath) || !Path.IsPathFullyQualified(ExecutablePath) ||
                    string.IsNullOrWhiteSpace(BackupRootPath) || !Path.IsPathFullyQualified(BackupRootPath))
                {
                    if (errors.Count == 0) errors.Add("원본·실행 파일·백업은 절대 경로로 지정하세요.");
                }
                else
                {
                    root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                    var backup = Path.TrimEndingDirectorySeparator(Path.GetFullPath(BackupRootPath));
                    var separator = Path.DirectorySeparatorChar;
                    if (string.Equals(root, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(root)!), StringComparison.OrdinalIgnoreCase))
                        errors.Add("드라이브·공유 루트를 원본으로 사용할 수 없습니다.");
                    if (root.Equals(backup, StringComparison.OrdinalIgnoreCase) ||
                        root.StartsWith(string.Format("{0}{1}", backup, separator), StringComparison.OrdinalIgnoreCase))
                        errors.Add("백업 저장소는 원본과 같거나 원본의 상위 폴더일 수 없습니다.");
                    if (!Path.GetFullPath(ExecutablePath).StartsWith(string.Format("{0}{1}", root, separator), StringComparison.OrdinalIgnoreCase))
                        errors.Add("실행 파일은 원본 루트 아래에 있어야 합니다.");
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
            {
                errors.Add("원본·백업 경로 형식을 확인하세요.");
            }

            if (Retention.Enabled && Retention.KeepLatestCount <= 0 && Retention.KeepDays <= 0)
                errors.Add("보존 정책을 켜려면 보존 개수 또는 보존 기간을 1 이상으로 지정하세요.");
            if (Schedule.Enabled && !TimeSpan.TryParse(Schedule.TimeOfDay, out _))
                errors.Add("예약 시각 형식이 올바르지 않습니다. (예: 02:00)");
            if (Schedule.Enabled && Schedule.Frequency == ScheduleFrequency.Weekly && Schedule.DaysOfWeek.Count == 0)
                errors.Add("주간 예약은 요일을 하나 이상 선택하세요.");
            return errors;
        }
    }

}
