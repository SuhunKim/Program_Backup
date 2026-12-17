using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PC_Backup2;

/// <summary>대시보드의 "최근 14일" 막대 하나.</summary>
public sealed class DayBar
{
    public string Label { get; init; } = string.Empty;
    public int Count { get; init; }
    public double BarHeight { get; init; }
    public bool IsToday { get; init; }
    public string Tip => string.Format("{0}: {1}건", Label, Count);
}

/// <summary>점검 항목 하나(설정·백업 폴더·최근 백업·보존·예약 등).</summary>
public sealed class HealthItem
{
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public ChipKind Kind { get; init; }
    public string Glyph => Kind switch
    {
        ChipKind.Success => "",
        ChipKind.Warning => "",
        ChipKind.Danger => "",
        _ => ""
    };
}

public sealed class DashboardViewModel : PageViewModel
{
    private const double ChartHeight = 84;

    private int m_iTotalCount;
    private string m_sTotalSizeText = "-";
    private string m_sLatestText = "백업 없음";
    private string m_sLatestDetail = string.Empty;
    private int m_iWeekCount;
    private int m_iTodayCount;
    private string m_sSettingsIssue = string.Empty;

    public override string Title => "대시보드";
    public override string Subtitle => "백업 현황과 빠른 작업";

    public ObservableCollection<BackupRecord> RecentBackups { get; } = new();
    public ObservableCollection<DayBar> Activity { get; } = new();
    public ObservableCollection<HealthItem> Health { get; } = new();

    public ICommand BackupNowCommand { get; }
    public ICommand OpenRecoveryCommand { get; }
    public ICommand OpenHistoryCommand { get; }
    public ICommand OpenSettingCommand { get; }
    public ICommand RestoreRecordCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenBackupFolderCommand { get; }

    public DashboardViewModel(Services.ServiceHub hub, IUiServices ui) : base(hub, ui)
    {
        BackupNowCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.Backup));
        OpenRecoveryCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.Recovery));
        OpenHistoryCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.History));
        OpenSettingCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.Setting));
        RestoreRecordCommand = new RelayCommand(parameter => { if (parameter is BackupRecord record) _ = Ui.NavigateAsync(PageId.Recovery, record); });
        RefreshCommand = new AsyncRelayCommand(async () => { await Hub.RefreshCatalogAsync(); Ui.ShowToast("백업 목록을 새로 읽었습니다.", ToastKind.Success); });
        OpenBackupFolderCommand = new RelayCommand(() => Ui.OpenInExplorer(Hub.Current.BackupRootPath));

        Hub.CatalogChanged += (_, _) => RunOnUi(Reload);
        Hub.SettingsChanged += (_, _) => RunOnUi(Reload);
    }

    public int TotalCount { get => m_iTotalCount; private set => SetProperty(ref m_iTotalCount, value); }
    public string TotalSizeText { get => m_sTotalSizeText; private set => SetProperty(ref m_sTotalSizeText, value); }
    public string LatestText { get => m_sLatestText; private set => SetProperty(ref m_sLatestText, value); }
    public string LatestDetail { get => m_sLatestDetail; private set => SetProperty(ref m_sLatestDetail, value); }
    public int WeekCount { get => m_iWeekCount; private set => SetProperty(ref m_iWeekCount, value); }
    public int TodayCount { get => m_iTodayCount; private set => SetProperty(ref m_iTodayCount, value); }
    public bool HasRecent => RecentBackups.Count > 0;
    public bool HasSettingsIssue => m_sSettingsIssue.Length > 0;
    public string SettingsIssue { get => m_sSettingsIssue; private set { if (SetProperty(ref m_sSettingsIssue, value)) OnPropertyChanged(nameof(HasSettingsIssue)); } }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public override async Task OnShownAsync(object? parameter)
    {
        Reload();
        await Hub.RefreshCatalogAsync();
    }

    /// <summary>이미 읽어 둔 카탈로그로 화면 수치를 다시 계산한다(디스크는 읽지 않는다).</summary>
    // [Claude - 2026.12.17] 대시보드 수치/막대/점검 항목 재계산
    private void Reload()
    {
        var now = DateTime.Now;
        var all = Hub.Catalog.GetAll().OrderByDescending(record => record.CreatedAt).ToList();
        var settings = Hub.Current;

        TotalCount = all.Count;
        var known = all.Where(record => record.SizeBytes >= 0).Sum(record => record.SizeBytes);
        TotalSizeText = all.Count == 0 ? "-" : ByteFormat.Format(known);
        TodayCount = all.Count(record => record.CreatedAt.Date == now.Date);
        WeekCount = all.Count(record => record.CreatedAt >= now.Date.AddDays(-6));

        if (all.Count == 0)
        {
            LatestText = "백업 없음";
            LatestDetail = "첫 백업을 만들어 보세요";
        }
        else
        {
            LatestText = RelativeTime.Format(all[0].CreatedAt, now);
            LatestDetail = string.Format("{0} · {1}", all[0].DateTimeText, all[0].KindText);
        }

        RecentBackups.Clear();
        foreach (var record in all.Take(6)) RecentBackups.Add(record);
        OnPropertyChanged(nameof(HasRecent));

        BuildActivity(all, now);
        BuildHealth(all, now, settings);
    }

    private void BuildActivity(IReadOnlyList<BackupRecord> all, DateTime now)
    {
        var counts = Enumerable.Range(0, 14)
            .Select(offset => now.Date.AddDays(offset - 13))
            .Select(day => (Day: day, Count: all.Count(record => record.CreatedAt.Date == day)))
            .ToList();
        var max = Math.Max(1, counts.Max(item => item.Count));
        Activity.Clear();
        foreach (var (day, count) in counts)
        {
            Activity.Add(new DayBar
            {
                Label = day.ToString("MM/dd"),
                Count = count,
                IsToday = day == now.Date,
                // 0건도 바닥에 얇은 선이 보이도록 최소 높이를 둔다.
                BarHeight = count == 0 ? 3 : Math.Max(8, ChartHeight * count / max)
            });
        }
    }

    private void BuildHealth(IReadOnlyList<BackupRecord> all, DateTime now, AppSettings settings)
    {
        var errors = settings.Validate();
        SettingsIssue = errors.Count == 0 ? string.Empty : string.Join(" · ", errors.Take(2));

        Health.Clear();
        Health.Add(errors.Count == 0
            ? new HealthItem { Title = "설정", Detail = "대상 프로그램과 경로가 올바릅니다", Kind = ChipKind.Success }
            : new HealthItem { Title = "설정", Detail = string.Format("{0}건 확인 필요", errors.Count), Kind = ChipKind.Danger });

        var backupRootOk = !string.IsNullOrWhiteSpace(settings.BackupRootPath) && Directory.Exists(settings.BackupRootPath);
        Health.Add(backupRootOk
            ? new HealthItem { Title = "백업 폴더", Detail = FreeSpaceText(settings.BackupRootPath), Kind = ChipKind.Success }
            : new HealthItem { Title = "백업 폴더", Detail = "폴더가 없습니다. 첫 백업 때 만들어집니다", Kind = ChipKind.Warning });

        if (all.Count == 0)
            Health.Add(new HealthItem { Title = "최근 백업", Detail = "아직 백업이 없습니다", Kind = ChipKind.Warning });
        else
        {
            var age = now - all[0].CreatedAt;
            Health.Add(new HealthItem
            {
                Title = "최근 백업",
                Detail = RelativeTime.Format(all[0].CreatedAt, now),
                Kind = age.TotalDays <= 7 ? ChipKind.Success : ChipKind.Warning
            });
        }

        var unverified = all.Count(record => record.Manifest is null && record.MetadataError.Length == 0);
        var broken = all.Count(record => record.MetadataError.Length > 0);
        if (broken > 0)
            Health.Add(new HealthItem { Title = "무결성 정보", Detail = string.Format("읽을 수 없는 백업 {0}건", broken), Kind = ChipKind.Danger });
        else if (all.Count > 0)
            Health.Add(new HealthItem
            {
                Title = "무결성 정보",
                Detail = unverified == 0 ? "모든 백업에 SHA-256 정보가 있습니다" : string.Format("구버전 백업 {0}건은 검증 정보가 없습니다", unverified),
                Kind = unverified == 0 ? ChipKind.Success : ChipKind.Info
            });

        Health.Add(settings.Retention.Enabled
            ? new HealthItem { Title = "보존 정책", Detail = RetentionText(settings.Retention), Kind = ChipKind.Success }
            : new HealthItem { Title = "보존 정책", Detail = "꺼짐 · 백업이 계속 쌓입니다", Kind = ChipKind.Info });

        Health.Add(settings.Schedule.Enabled
            ? new HealthItem { Title = "자동 백업", Detail = ScheduleText(settings.Schedule), Kind = ChipKind.Success }
            : new HealthItem { Title = "자동 백업", Detail = "예약되지 않음", Kind = ChipKind.Info });
    }

    private static string FreeSpaceText(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return "정상";
            return string.Format("여유 공간 {0}", ByteFormat.Format(new DriveInfo(root).AvailableFreeSpace));
        }
        catch { return "정상"; }
    }

    private static string RetentionText(RetentionPolicy policy)
    {
        var parts = new List<string>();
        if (policy.KeepLatestCount > 0) parts.Add(string.Format("최근 {0}개", policy.KeepLatestCount));
        if (policy.KeepDays > 0) parts.Add(string.Format("{0}일", policy.KeepDays));
        return parts.Count == 0 ? "켜짐" : string.Format("{0} 유지", string.Join(" · ", parts));
    }

    internal static string ScheduleText(ScheduleSettings schedule) => schedule.Frequency switch
    {
        ScheduleFrequency.Weekly => string.Format("매주 {0} {1}", string.Join("·", schedule.DaysOfWeek.Select(DayName)), schedule.TimeOfDay),
        _ => string.Format("매일 {0}", schedule.TimeOfDay)
    };

    private static string DayName(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "월",
        DayOfWeek.Tuesday => "화",
        DayOfWeek.Wednesday => "수",
        DayOfWeek.Thursday => "목",
        DayOfWeek.Friday => "금",
        DayOfWeek.Saturday => "토",
        _ => "일"
    };
}
