using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;

namespace PC_Backup2;

/// <summary>예약 요일 체크 하나.</summary>
public sealed class DayToggle : ViewModelBase
{
    private bool m_bIsChecked;
    private readonly Action m_oChanged;

    public DayToggle(DayOfWeek day, string label, bool isChecked, Action changed)
    {
        Day = day;
        Label = label;
        m_bIsChecked = isChecked;
        m_oChanged = changed;
    }

    public DayOfWeek Day { get; }
    public string Label { get; }
    public bool IsChecked
    {
        get => m_bIsChecked;
        set { if (SetProperty(ref m_bIsChecked, value)) m_oChanged(); }
    }
}

/// <summary>
/// 환경 설정 화면. 저장하기 전까지는 복사본(draft)만 고치고, 바뀐 내용이 있으면 저장 바가 나타난다.
/// 저장 전에 모든 값을 검증하며, 오류가 있으면 저장할 수 없다.
/// </summary>
public sealed class SettingViewModel : PageViewModel
{
    private static readonly JsonSerializerOptions SignatureOptions = new();

    private AppSettings m_oDraft = new();
    private string m_sSavedSignature = string.Empty;
    private bool m_bIsDirty;
    private string m_sNewFolderName = string.Empty;
    private string m_sRetentionLatestText = "30";
    private string m_sRetentionDaysText = "0";
    private string m_sScheduleTimeText = "02:00";
    private string m_sScheduleStatus = "확인 중…";
    private bool m_bScheduleRegistered;
    private bool m_bLoading;

    public override string Title => "환경 설정";
    public override string Subtitle => "대상 프로그램과 백업 방식을 정합니다";

    public ObservableCollection<string> SelectiveFolders { get; } = new();
    public ObservableCollection<string> Errors { get; } = new();
    public ObservableCollection<DayToggle> Days { get; } = new();

    public ICommand BrowseExecutableCommand { get; }
    public ICommand BrowseSourceCommand { get; }
    public ICommand BrowseBackupCommand { get; }
    public ICommand ClearSourceCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand BrowseFolderCommand { get; }
    public ICommand RemoveFolderCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand DiscardCommand { get; }
    public ICommand ImportLegacyCommand { get; }
    public ICommand RegisterScheduleCommand { get; }
    public ICommand UnregisterScheduleCommand { get; }
    public ICommand OpenLogFolderCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand SetLightCommand { get; }
    public ICommand SetDarkCommand { get; }

    public SettingViewModel(Services.ServiceHub hub, IUiServices ui) : base(hub, ui)
    {
        BrowseExecutableCommand = new RelayCommand(BrowseExecutable);
        BrowseSourceCommand = new RelayCommand(() => PickInto("원본 루트 폴더 선택", SourceRootPath, path => SourceRootPath = path));
        BrowseBackupCommand = new RelayCommand(() => PickInto("백업 저장 폴더 선택", BackupRootPath, path => BackupRootPath = path));
        ClearSourceCommand = new RelayCommand(() => SourceRootPath = string.Empty);
        AddFolderCommand = new RelayCommand(AddTypedFolder);
        BrowseFolderCommand = new RelayCommand(BrowseFolder);
        RemoveFolderCommand = new RelayCommand(parameter => { if (parameter is string name) RemoveFolder(name); });
        SaveCommand = new RelayCommand(Save, () => m_bIsDirty && Errors.Count == 0);
        DiscardCommand = new RelayCommand(() => LoadDraft(Hub.Current), () => m_bIsDirty);
        ImportLegacyCommand = new RelayCommand(ImportLegacy);
        RegisterScheduleCommand = new AsyncRelayCommand(RegisterScheduleAsync, () => !m_bIsDirty);
        UnregisterScheduleCommand = new AsyncRelayCommand(UnregisterScheduleAsync, () => m_bScheduleRegistered);
        OpenLogFolderCommand = new RelayCommand(() => Ui.OpenInExplorer(AppPaths.LogRoot));
        OpenDataFolderCommand = new RelayCommand(() => Ui.OpenInExplorer(AppPaths.DataRoot));
        SetLightCommand = new RelayCommand(() => ChangeTheme(ThemeManager.Light));
        SetDarkCommand = new RelayCommand(() => ChangeTheme(ThemeManager.Dark));

        foreach (var (day, label) in new[]
                 {
                     (DayOfWeek.Monday, "월"), (DayOfWeek.Tuesday, "화"), (DayOfWeek.Wednesday, "수"), (DayOfWeek.Thursday, "목"),
                     (DayOfWeek.Friday, "금"), (DayOfWeek.Saturday, "토"), (DayOfWeek.Sunday, "일")
                 })
            Days.Add(new DayToggle(day, label, false, OnDayChanged));

        Hub.SettingsChanged += (_, _) => UiThread.Run(() => { if (!m_bIsDirty) LoadDraft(Hub.Current); });
        LoadDraft(Hub.Current);
    }

    // ───────── 초안 불러오기 / 변경 추적 ─────────

    // [Claude - 2026.12.17] 저장된 설정을 화면용 초안으로 복사한다(원본 루트가 비어 있으면 비워 둔다).
    private void LoadDraft(AppSettings source)
    {
        m_bLoading = true;
        var copy = source.Snapshot();
        if (string.IsNullOrWhiteSpace(source.SourceRootPath)) copy.SourceRootPath = string.Empty;
        m_oDraft = copy;
        m_sSavedSignature = Signature(copy);

        SelectiveFolders.Clear();
        foreach (var name in copy.SelectiveFolderNames) SelectiveFolders.Add(name);
        m_sRetentionLatestText = copy.Retention.KeepLatestCount.ToString(CultureInfo.InvariantCulture);
        m_sRetentionDaysText = copy.Retention.KeepDays.ToString(CultureInfo.InvariantCulture);
        m_sScheduleTimeText = copy.Schedule.TimeOfDay;
        foreach (var toggle in Days) toggle.IsChecked = copy.Schedule.DaysOfWeek.Contains(toggle.Day);
        m_bLoading = false;

        OnPropertyChanged(string.Empty);
        Recompute();
    }

    private static string Signature(AppSettings settings) => JsonSerializer.Serialize(settings, SignatureOptions);

    private void Touch()
    {
        if (m_bLoading) return;
        Recompute();
    }

    private void OnDayChanged()
    {
        if (m_bLoading) return;
        m_oDraft.Schedule.DaysOfWeek = Days.Where(item => item.IsChecked).Select(item => item.Day).ToList();
        Touch();
    }

    /// <summary>초안의 모든 값을 검증하고 바뀐 내용이 있는지 계산한다.</summary>
    // [Claude - 2026.12.17] 검증 + 변경 여부 계산
    private void Recompute()
    {
        m_oDraft.SelectiveFolderNames = SelectiveFolders.ToList();
        var errors = new List<string>(m_oDraft.Validate());

        if (!int.TryParse(m_sRetentionLatestText, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            errors.Add("보존할 백업 개수는 0 이상의 숫자로 입력하세요.");
        if (!int.TryParse(m_sRetentionDaysText, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            errors.Add("보존 기간(일)은 0 이상의 숫자로 입력하세요.");

        if (!TimeSpan.TryParseExact(m_sScheduleTimeText, @"h\:mm", CultureInfo.InvariantCulture, out _)
            && !TimeSpan.TryParseExact(m_sScheduleTimeText, @"hh\:mm", CultureInfo.InvariantCulture, out _))
            errors.Add("예약 시각은 24시간제 HH:mm 형식으로 입력하세요. (예: 02:30)");
        if (m_oDraft.Schedule.Enabled && m_oDraft.Schedule.Frequency == ScheduleFrequency.Weekly && m_oDraft.Schedule.DaysOfWeek.Count == 0)
            errors.Add("주간 예약은 요일을 하나 이상 선택하세요.");

        Errors.Clear();
        foreach (var error in errors.Distinct()) Errors.Add(error);

        m_bIsDirty = Signature(m_oDraft) != m_sSavedSignature;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(InferredSourceRoot));
        OnPropertyChanged(nameof(SourceHint));
        OnPropertyChanged(nameof(FolderCountText));
        CommandManager.InvalidateRequerySuggested();
    }

    public bool IsDirty => m_bIsDirty;
    public bool HasErrors => Errors.Count > 0;
    public string InferredSourceRoot => m_oDraft.GetSourceRoot();
    public string SourceHint => string.IsNullOrWhiteSpace(m_oDraft.SourceRootPath)
        ? string.Format("비워 두면 자동으로 계산합니다: {0}", string.IsNullOrEmpty(InferredSourceRoot) ? "(실행 파일을 먼저 선택하세요)" : InferredSourceRoot)
        : "직접 지정한 폴더를 원본 루트로 사용합니다.";
    public string FolderCountText => string.Format("{0}개 지정됨", SelectiveFolders.Count);

    // ───────── 프로젝트 / 경로 ─────────
    public string TargetProjectName
    {
        get => m_oDraft.TargetProjectName;
        set { if (m_oDraft.TargetProjectName == value) return; m_oDraft.TargetProjectName = value; OnPropertyChanged(); Touch(); }
    }

    public string ExecutablePath
    {
        get => m_oDraft.ExecutablePath;
        set { if (m_oDraft.ExecutablePath == value) return; m_oDraft.ExecutablePath = value; OnPropertyChanged(); Touch(); }
    }

    public string SourceRootPath
    {
        get => m_oDraft.SourceRootPath;
        set { if (m_oDraft.SourceRootPath == value) return; m_oDraft.SourceRootPath = value; OnPropertyChanged(); Touch(); }
    }

    public string BackupRootPath
    {
        get => m_oDraft.BackupRootPath;
        set { if (m_oDraft.BackupRootPath == value) return; m_oDraft.BackupRootPath = value; OnPropertyChanged(); Touch(); }
    }

    // ───────── 옵션 ─────────
    public bool AutoBackupBeforeRestore
    {
        get => m_oDraft.AutoBackupBeforeRestore;
        set { if (m_oDraft.AutoBackupBeforeRestore == value) return; m_oDraft.AutoBackupBeforeRestore = value; OnPropertyChanged(); Touch(); }
    }

    public bool CompareBeforeRestore
    {
        get => m_oDraft.CompareBeforeRestore;
        set { if (m_oDraft.CompareBeforeRestore == value) return; m_oDraft.CompareBeforeRestore = value; OnPropertyChanged(); Touch(); }
    }

    public bool RestartAfterRestore
    {
        get => m_oDraft.RestartAfterRestore;
        set { if (m_oDraft.RestartAfterRestore == value) return; m_oDraft.RestartAfterRestore = value; OnPropertyChanged(); Touch(); }
    }

    public bool CheckFileLocksBeforeBackup
    {
        get => m_oDraft.CheckFileLocksBeforeBackup;
        set { if (m_oDraft.CheckFileLocksBeforeBackup == value) return; m_oDraft.CheckFileLocksBeforeBackup = value; OnPropertyChanged(); Touch(); }
    }

    public bool AppendProjectNameToFileName
    {
        get => m_oDraft.AppendProjectNameToFileName;
        set { if (m_oDraft.AppendProjectNameToFileName == value) return; m_oDraft.AppendProjectNameToFileName = value; OnPropertyChanged(); Touch(); }
    }

    // ───────── 보존 정책 ─────────
    public bool RetentionEnabled
    {
        get => m_oDraft.Retention.Enabled;
        set { if (m_oDraft.Retention.Enabled == value) return; m_oDraft.Retention.Enabled = value; OnPropertyChanged(); Touch(); }
    }

    public string RetentionLatestText
    {
        get => m_sRetentionLatestText;
        set
        {
            if (m_sRetentionLatestText == value) return;
            m_sRetentionLatestText = value;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) m_oDraft.Retention.KeepLatestCount = number;
            OnPropertyChanged();
            Touch();
        }
    }

    public string RetentionDaysText
    {
        get => m_sRetentionDaysText;
        set
        {
            if (m_sRetentionDaysText == value) return;
            m_sRetentionDaysText = value;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) m_oDraft.Retention.KeepDays = number;
            OnPropertyChanged();
            Touch();
        }
    }

    // ───────── 예약 ─────────
    public bool ScheduleEnabled
    {
        get => m_oDraft.Schedule.Enabled;
        set { if (m_oDraft.Schedule.Enabled == value) return; m_oDraft.Schedule.Enabled = value; OnPropertyChanged(); Touch(); }
    }

    public bool ScheduleDaily
    {
        get => m_oDraft.Schedule.Frequency == ScheduleFrequency.Daily;
        set { if (value) SetFrequency(ScheduleFrequency.Daily); }
    }

    public bool ScheduleWeekly
    {
        get => m_oDraft.Schedule.Frequency == ScheduleFrequency.Weekly;
        set { if (value) SetFrequency(ScheduleFrequency.Weekly); }
    }

    private void SetFrequency(ScheduleFrequency frequency)
    {
        if (m_oDraft.Schedule.Frequency == frequency) return;
        m_oDraft.Schedule.Frequency = frequency;
        OnPropertyChanged(nameof(ScheduleDaily));
        OnPropertyChanged(nameof(ScheduleWeekly));
        Touch();
    }

    public string ScheduleTimeText
    {
        get => m_sScheduleTimeText;
        set
        {
            if (m_sScheduleTimeText == value) return;
            m_sScheduleTimeText = value;
            if (TimeSpan.TryParseExact(value, @"h\:mm", CultureInfo.InvariantCulture, out var time)
                || TimeSpan.TryParseExact(value, @"hh\:mm", CultureInfo.InvariantCulture, out time))
                m_oDraft.Schedule.TimeOfDay = string.Format("{0:00}:{1:00}", time.Hours, time.Minutes);
            OnPropertyChanged();
            Touch();
        }
    }

    public bool ScheduleKindFull
    {
        get => m_oDraft.Schedule.Kind == BackupKind.FullZip;
        set { if (value) SetScheduleKind(BackupKind.FullZip); }
    }

    public bool ScheduleKindSelective
    {
        get => m_oDraft.Schedule.Kind == BackupKind.SelectiveFolders;
        set { if (value) SetScheduleKind(BackupKind.SelectiveFolders); }
    }

    private void SetScheduleKind(BackupKind kind)
    {
        if (m_oDraft.Schedule.Kind == kind) return;
        m_oDraft.Schedule.Kind = kind;
        OnPropertyChanged(nameof(ScheduleKindFull));
        OnPropertyChanged(nameof(ScheduleKindSelective));
        Touch();
    }

    public string ScheduleStatus { get => m_sScheduleStatus; private set => SetProperty(ref m_sScheduleStatus, value); }
    public bool ScheduleRegistered { get => m_bScheduleRegistered; private set { if (SetProperty(ref m_bScheduleRegistered, value)) CommandManager.InvalidateRequerySuggested(); } }

    // ───────── 테마 ─────────
    public bool IsLight => ThemeManager.Current == ThemeManager.Light;
    public bool IsDarkTheme => ThemeManager.Current == ThemeManager.Dark;

    private void ChangeTheme(string theme)
    {
        Ui.SetTheme(theme);
        m_oDraft.Theme = theme;
        // 테마는 즉시 저장되므로 "저장 전 변경"으로 보지 않는다.
        m_sSavedSignature = Signature(CloneWithSavedTheme());
        OnPropertyChanged(nameof(IsLight));
        OnPropertyChanged(nameof(IsDarkTheme));
        Recompute();
    }

    private AppSettings CloneWithSavedTheme()
    {
        var saved = JsonSerializer.Deserialize<AppSettings>(m_sSavedSignature) ?? new AppSettings();
        saved.Theme = m_oDraft.Theme;
        return saved;
    }

    // ───────── 진입 ─────────
    public override async Task OnShownAsync(object? parameter)
    {
        if (!m_bIsDirty) LoadDraft(Hub.Current);
        OnPropertyChanged(nameof(IsLight));
        OnPropertyChanged(nameof(IsDarkTheme));
        await RefreshScheduleStatusAsync();
    }

    private async Task RefreshScheduleStatusAsync()
    {
        ScheduleStatus = "확인 중…";
        var registered = await Hub.Scheduler.IsRegisteredAsync();
        ScheduleRegistered = registered;
        ScheduleStatus = registered ? "작업 스케줄러에 등록되어 있습니다" : "작업 스케줄러에 등록되어 있지 않습니다";
    }

    // ───────── 선택 도우미 ─────────
    private void BrowseExecutable()
    {
        var initial = string.IsNullOrWhiteSpace(ExecutablePath) ? null : Path.GetDirectoryName(ExecutablePath);
        var path = Ui.PickFile("대상 프로그램 실행 파일 선택", "실행 파일 (*.exe)|*.exe|모든 파일 (*.*)|*.*", initial);
        if (path is null) return;
        ExecutablePath = path;
        if (string.IsNullOrWhiteSpace(TargetProjectName)) TargetProjectName = Path.GetFileNameWithoutExtension(path);
    }

    private void PickInto(string title, string current, Action<string> assign)
    {
        var path = Ui.PickFolder(title, string.IsNullOrWhiteSpace(current) ? null : current);
        if (path is not null) assign(path);
    }

    // ───────── 선별 폴더 ─────────
    public string NewFolderName
    {
        get => m_sNewFolderName;
        set => SetProperty(ref m_sNewFolderName, value);
    }

    private void AddTypedFolder()
    {
        if (AddFolder(m_sNewFolderName)) NewFolderName = string.Empty;
    }

    private void BrowseFolder()
    {
        var root = InferredSourceRoot;
        var path = Ui.PickFolder("선별 백업에 포함할 폴더 선택", string.IsNullOrWhiteSpace(root) ? null : root);
        if (path is not null) AddFolderFromPath(path);
    }

    /// <summary>탐색기에서 끌어다 놓은 폴더 등 절대 경로를 원본 루트 기준 상대 폴더명으로 바꿔 추가한다.</summary>
    // [Claude - 2026.12.17] 절대 경로 → 원본 루트 기준 선별 폴더 추가
    public void AddFolderFromPath(string path)
    {
        var root = InferredSourceRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            Ui.ShowToast("먼저 실행 파일을 선택해 원본 루트를 정하세요.", ToastKind.Warning);
            return;
        }
        var relative = Path.GetRelativePath(root, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative == ".")
        {
            Ui.ShowToast(string.Format("원본 루트({0}) 안의 폴더만 추가할 수 있습니다.", root), ToastKind.Warning);
            return;
        }
        AddFolder(relative.Replace('\\', '/'));
    }

    private bool AddFolder(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return false;
        if (!FileNaming.IsValidRelativeFolder(name))
        {
            Ui.ShowToast(string.Format("'{0}' 은(는) 올바른 폴더 이름이 아닙니다.", name), ToastKind.Warning);
            return false;
        }
        if (SelectiveFolders.Any(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)))
        {
            Ui.ShowToast("이미 추가된 폴더입니다.", ToastKind.Info);
            return false;
        }
        SelectiveFolders.Add(name);
        Touch();
        return true;
    }

    private void RemoveFolder(string name)
    {
        if (SelectiveFolders.Count <= 1)
        {
            Ui.ShowToast("선별 폴더는 최소 1개가 필요합니다.", ToastKind.Warning);
            return;
        }
        SelectiveFolders.Remove(name);
        Touch();
    }

    // ───────── 저장 / 가져오기 ─────────
    // [Claude - 2026.12.17] 검증 통과 시 설정 저장
    private void Save()
    {
        Recompute();
        if (Errors.Count > 0) return;
        try
        {
            var toSave = JsonSerializer.Deserialize<AppSettings>(Signature(m_oDraft)) ?? m_oDraft;
            Hub.SaveSettings(toSave);
            Hub.Log.LogInfo("설정을 저장했습니다.", "Settings");
            LoadDraft(Hub.Current);
            Ui.ShowToast("설정을 저장했습니다.", ToastKind.Success);
        }
        catch (Exception exception)
        {
            Hub.Log.LogError("설정 저장 실패", exception, "Settings");
            _ = Ui.AlertAsync("설정을 저장하지 못했습니다", exception.Message, ToastKind.Error);
        }
    }

    private void ImportLegacy()
    {
        var path = Ui.PickFile("기존 PC_BackUp 설정 파일 선택", "XML 설정 (*.xml)|*.xml|모든 파일 (*.*)|*.*");
        if (path is null) return;
        try
        {
            var imported = Hub.SettingsStore.ImportLegacyXml(path, m_oDraft);
            m_bLoading = true;
            m_oDraft = imported;
            SelectiveFolders.Clear();
            foreach (var name in imported.SelectiveFolderNames) SelectiveFolders.Add(name);
            m_sRetentionLatestText = imported.Retention.KeepLatestCount.ToString(CultureInfo.InvariantCulture);
            m_sRetentionDaysText = imported.Retention.KeepDays.ToString(CultureInfo.InvariantCulture);
            m_sScheduleTimeText = imported.Schedule.TimeOfDay;
            foreach (var toggle in Days) toggle.IsChecked = imported.Schedule.DaysOfWeek.Contains(toggle.Day);
            m_bLoading = false;
            OnPropertyChanged(string.Empty);
            Recompute();
            Ui.ShowToast("기존 설정을 불러왔습니다. 내용을 확인한 뒤 저장하세요.", ToastKind.Success);
        }
        catch (Exception exception)
        {
            m_bLoading = false;
            Hub.Log.LogError("기존 설정 가져오기 실패", exception, "Settings");
            _ = Ui.AlertAsync("가져오지 못했습니다", exception.Message, ToastKind.Error);
        }
    }

    // ───────── 예약 등록 ─────────
    private async Task RegisterScheduleAsync()
    {
        var schedule = Hub.Current.Schedule;
        if (!schedule.Enabled)
        {
            await Ui.AlertAsync("예약이 꺼져 있습니다", "'자동 백업 사용'을 켜고 저장한 뒤 등록하세요.", ToastKind.Warning);
            return;
        }
        var errors = Hub.Current.Validate();
        if (errors.Count > 0)
        {
            await Ui.AlertAsync("설정을 확인하세요", string.Join("\n", errors), ToastKind.Warning);
            return;
        }
        var ok = await Ui.ConfirmAsync("작업 스케줄러에 등록할까요?",
            string.Format("{0}\n이 컴퓨터의 작업 스케줄러에 \"{1}\" 작업이 만들어지며, 로그인한 사용자 권한으로 실행됩니다.",
                DashboardViewModel.ScheduleText(schedule), Services.SchedulerService.TaskName), "등록", "취소");
        if (!ok) return;
        var result = await Hub.Scheduler.RegisterAsync(schedule);
        Hub.Log.LogResult("Schedule", result);
        if (result.Succeeded) Ui.ShowToast("자동 백업을 등록했습니다.", ToastKind.Success);
        else await Ui.AlertAsync("등록하지 못했습니다", result.Message, ToastKind.Error);
        await RefreshScheduleStatusAsync();
    }

    private async Task UnregisterScheduleAsync()
    {
        var ok = await Ui.ConfirmAsync("예약을 해제할까요?", "작업 스케줄러에서 자동 백업 작업을 삭제합니다. 이미 만든 백업은 그대로 남습니다.", "해제", "취소", danger: true);
        if (!ok) return;
        var result = await Hub.Scheduler.UnregisterAsync();
        Hub.Log.LogResult("Schedule", result);
        if (result.Succeeded) Ui.ShowToast("자동 백업 예약을 해제했습니다.", ToastKind.Success);
        else await Ui.AlertAsync("해제하지 못했습니다", result.Message, ToastKind.Error);
        await RefreshScheduleStatusAsync();
    }
}
