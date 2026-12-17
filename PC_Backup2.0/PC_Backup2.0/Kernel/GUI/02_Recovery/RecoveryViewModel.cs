using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PC_Backup2;

/// <summary>복원 화면 달력의 날짜 칸 하나.</summary>
public sealed class CalendarDay : ViewModelBase
{
    private bool m_bIsSelected;

    public DateTime Date { get; init; }
    public bool InMonth { get; init; }
    public bool IsToday { get; init; }
    public int Count { get; init; }
    public bool HasBackup => Count > 0;
    public string Label => Date.Day.ToString();
    public string Tip => Count > 0 ? string.Format("{0:yyyy-MM-dd} · 백업 {1}건", Date, Count) : string.Format("{0:yyyy-MM-dd}", Date);
    public bool IsSelected { get => m_bIsSelected; set => SetProperty(ref m_bIsSelected, value); }
}

/// <summary>현재와 백업의 차이 한 줄 + 선택 복원용 체크 상태.</summary>
public sealed class CompareItem : ViewModelBase
{
    private bool m_bIsChecked;

    public CompareItem(FileDifference diff)
    {
        Diff = diff;
        // 현재에만 있는 파일은 백업에 없으므로 복원 대상이 될 수 없다.
        IsRestorable = diff.Status != FileDiffStatus.OnlyInCurrent;
        m_bIsChecked = IsRestorable;
    }

    public FileDifference Diff { get; }
    public bool IsRestorable { get; }
    public string RelativePath => Diff.RelativePath;
    public string StatusText => Diff.Status switch
    {
        FileDiffStatus.Changed => "내용 변경",
        FileDiffStatus.OnlyInBackup => "복원 시 생성",
        _ => "복원해도 유지"
    };
    public ChipKind StatusKind => Diff.Status switch
    {
        FileDiffStatus.Changed => ChipKind.Warning,
        FileDiffStatus.OnlyInBackup => ChipKind.Success,
        _ => ChipKind.Info
    };
    public string SizeText => string.Format("현재 {0} → 백업 {1}", Diff.CurrentSizeText, Diff.BackupSizeText);
    public bool IsChecked { get => m_bIsChecked; set => SetProperty(ref m_bIsChecked, value && IsRestorable); }
}

public sealed class RecoveryViewModel : PageViewModel
{
    private DateTime m_dMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private DateTime? m_dSelectedDate;
    private BackupRecord? m_oSelectedRecord;
    private bool m_bIsWorking;
    private bool m_bHasResult;
    private ChipKind m_eResultKind = ChipKind.Success;
    private string m_sResultTitle = string.Empty;
    private string m_sResultMessage = string.Empty;
    private bool m_bHasCompare;
    private string m_sCompareSummary = string.Empty;
    private CompareItem? m_oSelectedDiff;
    private FilePreview? m_oPreview;
    private string m_sPreviewMessage = string.Empty;
    private CancellationTokenSource? m_oCts;
    private bool m_bSyncing;

    public override string Title => "복원";
    public override string Subtitle => "원하는 시점으로 되돌립니다";

    public ObservableCollection<CalendarDay> Days { get; } = new();
    public ObservableCollection<BackupRecord> DayBackups { get; } = new();
    public ObservableCollection<CompareItem> Differences { get; } = new();
    public ProgressTracker Progress { get; } = new();

    public ICommand PrevMonthCommand { get; }
    public ICommand NextMonthCommand { get; }
    public ICommand TodayCommand { get; }
    public ICommand SelectDayCommand { get; }
    public ICommand CompareCommand { get; }
    public ICommand RestoreAllCommand { get; }
    public ICommand RestoreSelectedCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand UncheckAllCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand DismissResultCommand { get; }
    public ICommand OpenSettingCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public RecoveryViewModel(Services.ServiceHub hub, IUiServices ui) : base(hub, ui)
    {
        PrevMonthCommand = new RelayCommand(() => ShowMonth(m_dMonth.AddMonths(-1)));
        NextMonthCommand = new RelayCommand(() => ShowMonth(m_dMonth.AddMonths(1)));
        TodayCommand = new RelayCommand(() => SelectDate(DateTime.Today));
        SelectDayCommand = new RelayCommand(parameter => { if (parameter is CalendarDay day) SelectDate(day.Date); });
        CompareCommand = new AsyncRelayCommand(CompareAsync, () => m_oSelectedRecord is not null && !m_bIsWorking);
        RestoreAllCommand = new AsyncRelayCommand(() => RestoreAsync(false), () => m_oSelectedRecord is not null && !m_bIsWorking);
        RestoreSelectedCommand = new AsyncRelayCommand(() => RestoreAsync(true), () => m_oSelectedRecord is not null && !m_bIsWorking && CheckedCount > 0);
        CheckAllCommand = new RelayCommand(() => SetAllChecked(true));
        UncheckAllCommand = new RelayCommand(() => SetAllChecked(false));
        CancelCommand = new RelayCommand(() => m_oCts?.Cancel(), () => m_bIsWorking);
        DismissResultCommand = new RelayCommand(() => HasResult = false);
        OpenSettingCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.Setting));
        OpenFolderCommand = new RelayCommand(() => { if (m_oSelectedRecord is not null) Ui.OpenInExplorer(m_oSelectedRecord.FullPath); });

        Hub.CatalogChanged += (_, _) => RunOnUi(RebuildCalendar);
        Hub.SettingsChanged += (_, _) => RunOnUi(() =>
        {
            OnPropertyChanged(nameof(AutoBackupBeforeRestore));
            OnPropertyChanged(nameof(CompareBeforeRestore));
            OnPropertyChanged(nameof(RestartAfterRestore));
        });
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    // ───────── 옵션(설정에 즉시 저장) ─────────
    public bool AutoBackupBeforeRestore
    {
        get => Hub.Current.AutoBackupBeforeRestore;
        set { if (value != Hub.Current.AutoBackupBeforeRestore) Hub.UpdateSettings(settings => settings.AutoBackupBeforeRestore = value); }
    }

    public bool CompareBeforeRestore
    {
        get => Hub.Current.CompareBeforeRestore;
        set { if (value != Hub.Current.CompareBeforeRestore) Hub.UpdateSettings(settings => settings.CompareBeforeRestore = value); }
    }

    public bool RestartAfterRestore
    {
        get => Hub.Current.RestartAfterRestore;
        set { if (value != Hub.Current.RestartAfterRestore) Hub.UpdateSettings(settings => settings.RestartAfterRestore = value); }
    }

    // ───────── 상태 ─────────
    public string MonthText => m_dMonth.ToString("yyyy년 M월");
    public bool HasSelection => m_oSelectedRecord is not null;
    public bool HasNoBackups => Hub.Catalog.GetAll().Count == 0;
    public string DayHeader => m_dSelectedDate is null ? "날짜를 선택하세요" : string.Format("{0:M월 d일 dddd}", m_dSelectedDate.Value);
    public bool HasDayBackups => DayBackups.Count > 0;
    public bool IsIdle => !m_bIsWorking;
    public bool IsWorking { get => m_bIsWorking; private set { if (SetProperty(ref m_bIsWorking, value)) OnPropertyChanged(nameof(IsIdle)); } }
    public bool HasResult { get => m_bHasResult; private set => SetProperty(ref m_bHasResult, value); }
    public ChipKind ResultKind { get => m_eResultKind; private set => SetProperty(ref m_eResultKind, value); }
    public string ResultTitle { get => m_sResultTitle; private set => SetProperty(ref m_sResultTitle, value); }
    public string ResultMessage { get => m_sResultMessage; private set => SetProperty(ref m_sResultMessage, value); }
    public bool HasCompare { get => m_bHasCompare; private set => SetProperty(ref m_bHasCompare, value); }
    public string CompareSummary { get => m_sCompareSummary; private set => SetProperty(ref m_sCompareSummary, value); }
    public int CheckedCount => Differences.Count(item => item.IsChecked);
    public string RestoreSelectedText => string.Format("선택한 {0}개 파일만 복원", CheckedCount);
    public bool HasNoDifferences => m_bHasCompare && Differences.Count == 0;
    public bool HasDifferences => Differences.Count > 0;

    public FilePreview? Preview { get => m_oPreview; private set { if (SetProperty(ref m_oPreview, value)) OnPropertyChanged(nameof(HasPreviewLines)); } }
    public bool HasPreviewLines => m_oPreview is { Lines.Count: > 0 };
    public string PreviewMessage { get => m_sPreviewMessage; private set => SetProperty(ref m_sPreviewMessage, value); }
    public string PreviewTitle => m_oSelectedDiff is null ? "파일을 선택하면 줄 단위 차이를 보여줍니다" : m_oSelectedDiff.RelativePath;
    public string PreviewStats => m_oPreview is null ? string.Empty : string.Format("복원하면 +{0}줄 / -{1}줄", m_oPreview.AddedCount, m_oPreview.RemovedCount);

    public DateTime? SelectedDate => m_dSelectedDate;

    public BackupRecord? SelectedRecord
    {
        get => m_oSelectedRecord;
        set
        {
            // 목록을 다시 채우는 동안 ListBox 가 선택을 null 로 되돌려 보내는 것은 무시한다.
            if (m_bSyncing && value is null) return;
            if (!SetProperty(ref m_oSelectedRecord, value)) return;
            ClearCompare();
            HasResult = false;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(DetailRows));
        }
    }

    public CompareItem? SelectedDiff
    {
        get => m_oSelectedDiff;
        set
        {
            if (!SetProperty(ref m_oSelectedDiff, value)) return;
            OnPropertyChanged(nameof(PreviewTitle));
            _ = LoadPreviewAsync(value);
        }
    }

    /// <summary>상세 카드에 보여줄 (항목, 값) 목록.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> DetailRows
    {
        get
        {
            var record = m_oSelectedRecord;
            if (record is null) return Array.Empty<KeyValuePair<string, string>>();
            var rows = new List<KeyValuePair<string, string>>
            {
                new("파일", record.FileName),
                new("종류", record.KindText),
                new("크기", record.SizeText),
                new("검증", record.VerificationText)
            };
            if (record.FileCount > 0) rows.Add(new("파일 수", string.Format("{0:N0}개", record.FileCount)));
            if (record.Manifest is { SelectedFolders.Count: > 0 } manifest && record.Kind == BackupKind.SelectiveFolders)
                rows.Add(new("선별 폴더", string.Join(", ", manifest.SelectedFolders)));
            return rows;
        }
    }

    // ───────── 진입 / 달력 ─────────
    public override async Task OnShownAsync(object? parameter)
    {
        RebuildCalendar();
        await Hub.RefreshCatalogAsync();
        if (parameter is BackupRecord record) SelectRecord(record);
        else if (m_oSelectedRecord is null)
        {
            var latest = Hub.Catalog.GetAll().OrderByDescending(item => item.CreatedAt).FirstOrDefault();
            if (latest is not null) SelectRecord(latest);
            else SelectDate(DateTime.Today);
        }
        OnPropertyChanged(nameof(HasNoBackups));
    }

    private void SelectRecord(BackupRecord record)
    {
        SelectDate(record.CreatedAt.Date);
        var match = DayBackups.FirstOrDefault(item => string.Equals(item.FullPath, record.FullPath, StringComparison.OrdinalIgnoreCase));
        SelectedRecord = match ?? record;
    }

    private void ShowMonth(DateTime month)
    {
        m_dMonth = new DateTime(month.Year, month.Month, 1);
        RebuildCalendar();
    }

    // [Claude - 2026.12.17] 날짜 선택: 해당 날짜의 백업 목록을 채우고 가장 최근 것을 고른다.
    private void SelectDate(DateTime date)
    {
        m_dSelectedDate = date.Date;
        if (date.Year != m_dMonth.Year || date.Month != m_dMonth.Month) m_dMonth = new DateTime(date.Year, date.Month, 1);
        DayBackups.Clear();
        foreach (var record in Hub.Catalog.GetByDate(date.Date).OrderByDescending(item => item.CreatedAt)) DayBackups.Add(record);
        RebuildCalendar();
        OnPropertyChanged(nameof(DayHeader));
        OnPropertyChanged(nameof(HasDayBackups));
        OnPropertyChanged(nameof(SelectedDate));
        SelectedRecord = DayBackups.FirstOrDefault();
    }

    // [Claude - 2026.12.17] 6주 x 7일 달력 칸 생성(일요일 시작), 백업 있는 날 표시
    private void RebuildCalendar()
    {
        var counts = Hub.Catalog.GetAll().GroupBy(record => record.CreatedAt.Date).ToDictionary(group => group.Key, group => group.Count());
        var first = m_dMonth;
        var start = first.AddDays(-(int)first.DayOfWeek);
        Days.Clear();
        for (var index = 0; index < 42; index++)
        {
            var date = start.AddDays(index);
            Days.Add(new CalendarDay
            {
                Date = date,
                InMonth = date.Month == first.Month,
                IsToday = date == DateTime.Today,
                Count = counts.TryGetValue(date, out var count) ? count : 0,
                IsSelected = m_dSelectedDate == date
            });
        }
        OnPropertyChanged(nameof(MonthText));
        OnPropertyChanged(nameof(HasNoBackups));
        // 목록이 바뀌었을 수 있으므로 선택된 날짜의 목록도 다시 맞춘다(선택된 백업은 유지).
        if (m_dSelectedDate is DateTime selected)
        {
            var current = m_oSelectedRecord?.FullPath;
            var fresh = Hub.Catalog.GetByDate(selected).OrderByDescending(item => item.CreatedAt).ToList();
            if (!fresh.Select(item => item.FullPath).SequenceEqual(DayBackups.Select(item => item.FullPath)))
            {
                m_bSyncing = true;
                try
                {
                    DayBackups.Clear();
                    foreach (var item in fresh) DayBackups.Add(item);
                }
                finally { m_bSyncing = false; }
                OnPropertyChanged(nameof(HasDayBackups));
                var keep = fresh.FirstOrDefault(item => string.Equals(item.FullPath, current, StringComparison.OrdinalIgnoreCase));
                if (keep is not null) m_oSelectedRecord = keep;
                else SelectedRecord = fresh.FirstOrDefault();
                OnPropertyChanged(nameof(SelectedRecord));
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    // ───────── 비교 ─────────
    private void ClearCompare()
    {
        Differences.Clear();
        HasCompare = false;
        CompareSummary = string.Empty;
        SelectedDiff = null;
        Preview = null;
        PreviewMessage = string.Empty;
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(RestoreSelectedText));
        OnPropertyChanged(nameof(HasNoDifferences));
        OnPropertyChanged(nameof(HasDifferences));
    }

    private void SetAllChecked(bool value)
    {
        foreach (var item in Differences) item.IsChecked = value;
        RefreshChecked();
    }

    public void RefreshChecked()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(RestoreSelectedText));
        CommandManager.InvalidateRequerySuggested();
    }

    // [Claude - 2026.12.17] 현재 파일과 선택한 백업을 파일 단위로 비교해 목록을 만든다.
    private async Task CompareAsync()
    {
        var record = m_oSelectedRecord;
        if (record is null) return;
        var errors = Hub.Current.Validate(false);
        if (errors.Count > 0)
        {
            await Ui.AlertAsync("설정을 확인하세요", string.Join("\n", errors), ToastKind.Warning);
            return;
        }

        HasResult = false;
        BeginWork("현재 상태와 비교하는 중");
        try
        {
            using (Hub.BeginOperation("비교"))
            {
                var result = await Hub.Comparison.CompareAsync(record, Hub.Current, new Progress<OperationProgress>(Progress.Report), m_oCts!.Token);
                if (result.IsCanceled)
                {
                    Ui.ShowToast("비교를 취소했습니다.", ToastKind.Warning);
                    return;
                }
                ApplyCompare(result);
            }
        }
        catch (Exception exception)
        {
            Hub.Log.LogError("비교 실패", exception, "Compare");
            ShowResult(ChipKind.Danger, "비교에 실패했습니다", exception.Message);
        }
        finally { EndWork(); }
    }

    private void ApplyCompare(FileCompareResult result)
    {
        Differences.Clear();
        foreach (var diff in result.Differences) Differences.Add(new CompareItem(diff));
        foreach (var item in Differences) item.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(CompareItem.IsChecked)) RefreshChecked(); };
        HasCompare = true;
        var changed = result.Differences.Count(diff => diff.Status == FileDiffStatus.Changed);
        var onlyBackup = result.Differences.Count(diff => diff.Status == FileDiffStatus.OnlyInBackup);
        var onlyCurrent = result.Differences.Count(diff => diff.Status == FileDiffStatus.OnlyInCurrent);
        CompareSummary = result.Differences.Count == 0
            ? string.Format("현재 상태와 동일합니다 ({0:N0}개 비교)", result.ComparedCount)
            : string.Format("내용 변경 {0} · 복원 시 생성 {1} · 복원해도 유지 {2}", changed, onlyBackup, onlyCurrent);
        OnPropertyChanged(nameof(HasNoDifferences));
        OnPropertyChanged(nameof(HasDifferences));
        RefreshChecked();
        SelectedDiff = Differences.FirstOrDefault();
    }

    private async Task LoadPreviewAsync(CompareItem? item)
    {
        Preview = null;
        PreviewMessage = string.Empty;
        OnPropertyChanged(nameof(PreviewStats));
        var record = m_oSelectedRecord;
        if (item is null || record is null) return;
        PreviewMessage = "불러오는 중…";
        try
        {
            var preview = await Hub.Comparison.PreviewAsync(record, Hub.Current, item.RelativePath);
            if (!ReferenceEquals(m_oSelectedDiff, item)) return;
            Preview = preview;
            PreviewMessage = preview.Lines.Count == 0 ? preview.Message : string.Empty;
            OnPropertyChanged(nameof(PreviewStats));
        }
        catch (Exception exception)
        {
            PreviewMessage = string.Format("미리보기를 만들지 못했습니다: {0}", exception.Message);
        }
    }

    // ───────── 복원 ─────────
    private void BeginWork(string stage)
    {
        m_oCts = new CancellationTokenSource();
        IsWorking = true;
        Progress.Start(stage);
    }

    private void EndWork()
    {
        Progress.Finish();
        IsWorking = false;
        m_oCts?.Dispose();
        m_oCts = null;
        CommandManager.InvalidateRequerySuggested();
    }

    private void ShowResult(ChipKind kind, string title, string message)
    {
        ResultKind = kind;
        ResultTitle = title;
        ResultMessage = message;
        HasResult = true;
    }

    /// <summary>한 작업 안의 여러 단계가 하나의 진행 막대를 쓰도록 start~start+span 구간으로 옮겨 보고한다.</summary>
    private IProgress<OperationProgress> Segment(int start, int span) =>
        new Progress<OperationProgress>(value => Progress.Report(value with { Percent = start + Math.Clamp(value.Percent, 0, 100) * span / 100 }));

    /// <summary>
    /// 복원 전체 흐름: 확인 → (선택) 변경 요약 → 실행 중 프로세스 종료 → (선택) 안전 백업 → 복원 → (선택) 재실행.
    /// 어느 단계든 사용자가 취소하면 그 시점에서 중단하며, 복원 자체는 RestoreTransaction 이 원자적으로 처리한다.
    /// </summary>
    // [Claude - 2026.12.17] 복원 흐름 오케스트레이션
    private async Task RestoreAsync(bool onlySelected)
    {
        var record = m_oSelectedRecord;
        if (record is null) return;
        var settings = Hub.Current.Snapshot();
        var errors = settings.Validate(false);
        if (errors.Count > 0)
        {
            await Ui.AlertAsync("설정을 확인하세요", string.Join("\n", errors), ToastKind.Warning);
            return;
        }

        IReadOnlyCollection<string>? onlyFiles = null;
        if (onlySelected)
        {
            onlyFiles = Differences.Where(item => item.IsChecked && item.IsRestorable).Select(item => item.RelativePath).ToList();
            if (onlyFiles.Count == 0) return;
        }

        var scope = onlyFiles is null
            ? string.Format("백업 전체({0})를 현재 위치에 덮어씁니다.", record.KindText)
            : string.Format("선택한 {0}개 파일만 덮어씁니다.", onlyFiles.Count);
        var notes = new List<string> { scope, string.Format("대상: {0}\n백업: {1}", settings.GetSourceRoot(), record.DateTimeText) };
        notes.Add("백업에 없는 현재 파일은 삭제하지 않습니다.");
        notes.Add(settings.AutoBackupBeforeRestore ? "복원 직전의 현재 상태를 안전 백업으로 먼저 보관합니다." : "안전 백업 없이 바로 덮어씁니다. (설정에서 켤 수 있습니다)");

        HasResult = false;
        BeginWork("준비하는 중");
        System.Diagnostics.Process[] processes = Array.Empty<System.Diagnostics.Process>();
        try
        {
            // 복원 전 비교 요약(옵션): 실제로 달라지는 파일 수를 확인창에 함께 보여준다.
            if (settings.CompareBeforeRestore && onlyFiles is null)
            {
                Progress.Report(new OperationProgress(0, "복원 전 변경 내용을 비교하는 중"));
                var compare = await Hub.Comparison.CompareAsync(record, settings, Segment(0, 10), m_oCts!.Token);
                if (compare.IsCanceled) { ShowResult(ChipKind.Warning, "복원을 취소했습니다", "아무것도 변경하지 않았습니다."); return; }
                var changing = compare.Differences.Count(diff => diff.Status != FileDiffStatus.OnlyInCurrent);
                notes.Insert(1, changing == 0 ? "현재 상태와 차이가 없어 바뀌는 파일이 없습니다." : string.Format("바뀌는 파일: {0}개", changing));
            }

            if (!await Ui.ConfirmAsync("복원할까요?", string.Join("\n\n", notes), "복원 실행", "취소", danger: true))
            {
                ShowResult(ChipKind.Warning, "복원을 취소했습니다", "아무것도 변경하지 않았습니다.");
                return;
            }

            // 대상 프로그램이 실행 중이면 파일이 잠겨 있으므로 종료 여부를 묻는다.
            processes = Hub.Recovery.GetRunningTargetProcesses(settings).ToArray();
            var restartTarget = false;
            if (processes.Length > 0)
            {
                var stop = await Ui.ConfirmAsync("대상 프로그램이 실행 중입니다",
                    string.Format("{0} 이(가) 실행 중입니다. 복원하려면 먼저 종료해야 합니다.\n지금 종료할까요?", settings.TargetProjectName), "종료하고 계속", "복원 취소", danger: true);
                if (!stop)
                {
                    foreach (var process in processes) process.Dispose();
                    processes = Array.Empty<System.Diagnostics.Process>();
                    ShowResult(ChipKind.Warning, "복원을 취소했습니다", "대상 프로그램이 계속 실행 중입니다.");
                    return;
                }
                Progress.Report(new OperationProgress(10, "대상 프로그램을 종료하는 중"));
                var stopped = await Hub.Recovery.StopProcessesAsync(processes);
                processes = Array.Empty<System.Diagnostics.Process>();
                if (!stopped.Succeeded)
                {
                    ShowResult(ChipKind.Danger, "복원하지 못했습니다", stopped.Message);
                    return;
                }
                restartTarget = true;
            }

            using (Hub.BeginOperation("복원"))
            {
                var restoreStart = 10;
                if (settings.AutoBackupBeforeRestore)
                {
                    Progress.Report(new OperationProgress(10, "현재 상태를 안전 백업하는 중"));
                    var (safetyResult, safetyRecord) = await Hub.Backup.CreateAsync(settings, BackupKind.FullZip, "autosafety", Segment(10, 40), m_oCts!.Token);
                    Hub.Log.LogResult("SafetyBackup", safetyResult);
                    if (safetyResult.IsCanceled) { ShowResult(ChipKind.Warning, "복원을 취소했습니다", "아무것도 변경하지 않았습니다."); return; }
                    if (!safetyResult.Succeeded)
                    {
                        var proceed = await Ui.ConfirmAsync("안전 백업에 실패했습니다",
                            string.Format("{0}\n\n안전 백업 없이 복원을 계속할까요?", safetyResult.Message), "그래도 복원", "복원 취소", danger: true);
                        if (!proceed) { ShowResult(ChipKind.Warning, "복원을 취소했습니다", "아무것도 변경하지 않았습니다."); return; }
                    }
                    else if (safetyRecord is not null) await Hub.RefreshCatalogAsync();
                    restoreStart = 50;
                }

                Progress.Report(new OperationProgress(restoreStart, "백업을 복원하는 중"));
                var result = await Hub.Recovery.RestoreAsync(record, settings, onlyFiles, Segment(restoreStart, 100 - restoreStart), m_oCts!.Token);
                Hub.Log.LogResult("Restore", result);
                await HandleRestoreResultAsync(result, settings, restartTarget);
            }
        }
        catch (Exception exception)
        {
            Hub.Log.LogError("복원 흐름 예외", exception, "Restore");
            ShowResult(ChipKind.Danger, "복원하지 못했습니다", exception.Message);
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
            EndWork();
        }
    }

    private async Task HandleRestoreResultAsync(OperationResult result, AppSettings settings, bool restartTarget)
    {
        if (result.Succeeded)
        {
            var message = result.Message;
            if (settings.RestartAfterRestore && restartTarget)
            {
                var started = Hub.Recovery.StartTarget(settings);
                message = string.Format("{0}\n{1}", message, started.Message);
            }
            ShowResult(ChipKind.Success, "복원이 완료되었습니다", message);
            Ui.ShowToast("복원을 완료했습니다.", ToastKind.Success);
            ClearCompare();
        }
        else if (result.IsCanceled)
            ShowResult(ChipKind.Warning, "복원을 취소했습니다", "원본은 취소 전 상태로 되돌렸습니다.");
        else
        {
            ShowResult(ChipKind.Danger, "복원하지 못했습니다", result.Message);
            Ui.ShowToast("복원에 실패했습니다. 원본은 보호되었습니다.", ToastKind.Error);
        }
        await Hub.RefreshCatalogAsync();
    }
}
