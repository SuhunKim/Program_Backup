using PC_Backup2.Services;

namespace PC_Backup2.SelfTest;

/// <summary>화면 ViewModel 을 창 없이 구동하기 위한 가짜 UI. 확인 대화상자 답은 ConfirmAnswer 로 정한다.</summary>
internal sealed class FakeUi : IUiServices
{
    public bool ConfirmAnswer { get; set; } = true;
    public List<string> Confirms { get; } = new();
    public List<string> Alerts { get; } = new();
    public List<string> Toasts { get; } = new();
    public List<PageId> Navigations { get; } = new();
    public string? FolderToPick { get; set; }
    public string? FileToPick { get; set; }

    public Task<bool> ConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool danger = false)
    {
        Confirms.Add(title);
        return Task.FromResult(ConfirmAnswer);
    }

    public Task AlertAsync(string title, string message, ToastKind kind = ToastKind.Info)
    {
        Alerts.Add(string.Format("{0}: {1}", title, message));
        return Task.CompletedTask;
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Info) => Toasts.Add(message);

    public Task NavigateAsync(PageId page, object? parameter = null)
    {
        Navigations.Add(page);
        return Task.CompletedTask;
    }

    public string? PickFolder(string title, string? initialDirectory = null) => FolderToPick;
    public string? PickFile(string title, string filter, string? initialDirectory = null) => FileToPick;
    public string? SaveFile(string title, string filter, string defaultName) => null;
    public void OpenInExplorer(string path) { }
    public void SetTheme(string theme) { }
}

internal static partial class Program
{
    private static readonly List<Exception> m_oCommandErrors = new();

    /// <summary>설정을 저장한 뒤 그 설정을 읽는 ServiceHub 를 만든다(CLI 와 같은 경로).</summary>
    private static ServiceHub NewHub(AppSettings settings)
    {
        new SettingsService().Save(settings);
        return new ServiceHub();
    }

    private static async Task WaitFor(Func<bool> condition, string what, int timeoutMs = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException(string.Format("{0} 을(를) 기다리다 시간 초과", what));
            await Task.Delay(25);
        }
    }

    /// <summary>async void 명령의 예외는 삼켜지므로 ErrorHandler 로 모아 테스트가 검사한다.</summary>
    private static void CaptureCommandErrors()
    {
        m_oCommandErrors.Clear();
        AsyncRelayCommand.ErrorHandler = exception => m_oCommandErrors.Add(exception);
    }

    private static void AssertNoCommandErrors() =>
        Assert(m_oCommandErrors.Count == 0, string.Format("명령 실행 중 예외: {0}", string.Join(" | ", m_oCommandErrors.Select(e => e.Message))));

    // ───────── 대시보드 ─────────
    private static async Task TestDashboardViewModel()
    {
        using var env = new TestEnv();
        await MakeBackup(env);
        await MakeBackup(env, BackupKind.SelectiveFolders, "n");
        var hub = NewHub(env.Settings);
        var vm = new DashboardViewModel(hub, new FakeUi());
        await vm.OnShownAsync(null);

        Assert(vm.TotalCount == 2 && vm.TodayCount == 2 && vm.WeekCount == 2, string.Format("카운트 오류: {0}/{1}/{2}", vm.TotalCount, vm.TodayCount, vm.WeekCount));
        Assert(vm.RecentBackups.Count == 2 && vm.HasRecent, "최근 백업 목록 오류");
        Assert(vm.Activity.Count == 14 && vm.Activity[^1].IsToday && vm.Activity[^1].Count == 2, "14일 활동 막대 오류");
        Assert(!vm.HasSettingsIssue && vm.Health.Any(item => item.Title == "설정" && item.Kind == ChipKind.Success), "정상 설정인데 경고가 표시됨");
        Assert(vm.Health.Any(item => item.Title == "무결성 정보" && item.Kind == ChipKind.Success), "무결성 점검 항목 오류");

        var empty = new DashboardViewModel(NewHub(new AppSettings { SelectiveFolderNames = new List<string> { "_bin" } }), new FakeUi());
        await empty.OnShownAsync(null);
        Assert(empty.HasSettingsIssue && !empty.HasRecent && empty.TotalCount == 0, "설정 미완료 상태 표시 오류");
        Assert(empty.Health.Any(item => item.Title == "설정" && item.Kind == ChipKind.Danger), "설정 오류 점검 항목 누락");
    }

    // ───────── 백업 화면 ─────────
    private static async Task TestBackupViewModel()
    {
        CaptureCommandErrors();
        using var env = new TestEnv();
        var hub = NewHub(env.Settings);
        var ui = new FakeUi();
        var vm = new BackupViewModel(hub, ui);
        await vm.OnShownAsync(null);

        Assert(!vm.HasSettingsError && vm.EstimateText.Contains("파일 "), string.Format("예상 규모 오류: {0}", vm.EstimateText));
        Assert(vm.FileNamePreview.EndsWith(".zip") && !vm.FileNamePreview.Contains("_files"), "전체 백업 이름 미리보기 오류");

        vm.IsSelective = true;
        vm.NameSuffix = "vmtest";
        Assert(vm.FileNamePreview.Contains("vmtest") && vm.FileNamePreview.EndsWith("_files.zip"), "선별 백업 이름 미리보기 오류");
        Assert(vm.StartCommand.CanExecute(null), "백업 시작 버튼이 비활성");
        vm.StartCommand.Execute(null);
        await WaitFor(() => vm.HasResult, "백업 완료");
        AssertNoCommandErrors();
        Assert(vm.ResultKind == ChipKind.Success && !vm.IsRunning, string.Format("백업 결과 오류: {0} / {1}", vm.ResultKind, vm.ResultMessage));
        Assert(vm.CanRestoreLast && Directory.GetFiles(env.Backup, "*vmtest_files.zip").Length == 1, "선별 백업 파일이 만들어지지 않음");
        Assert(hub.Catalog.GetAll().Count == 1, "백업 후 카탈로그 갱신 안 됨");

        var invalid = new BackupViewModel(NewHub(new AppSettings { SelectiveFolderNames = new List<string> { "_bin" } }), ui);
        await invalid.OnShownAsync(null);
        Assert(invalid.HasSettingsError && !invalid.StartCommand.CanExecute(null), "잘못된 설정에서 백업이 허용됨");
    }

    // ───────── 복원 화면 ─────────
    private static async Task TestRecoveryViewModel()
    {
        CaptureCommandErrors();
        using var env = new TestEnv();
        var original = env.Tree();
        var record = await MakeBackup(env);

        // 백업 이후 현재 상태를 바꾼다: 값 변경 / 파일 삭제 / 새 파일.
        env.Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">99</Item></Config>");
        File.Delete(env.P("_bin/lib.dll"));
        env.Write("ConfigFile/new.txt", "added after backup");
        var modifiedSettingsHash = env.Tree()["ConfigFile/settings.xml"];

        var hub = NewHub(env.Settings);
        var ui = new FakeUi();
        var vm = new RecoveryViewModel(hub, ui);
        await vm.OnShownAsync(record);
        Assert(vm.SelectedRecord?.FullPath == record.FullPath && vm.HasSelection, "전달한 백업이 선택되지 않음");
        Assert(vm.Days.Count == 42 && vm.Days.Any(day => day.HasBackup && day.IsSelected), "달력에 백업 날짜가 표시되지 않음");
        Assert(vm.DayBackups.Count == 1, "선택 날짜의 백업 목록 오류");

        // 비교 → 선택 복원
        vm.CompareCommand.Execute(null);
        await WaitFor(() => vm.HasCompare, "비교 완료");
        Assert(vm.Differences.Any(item => item.Diff.Status == FileDiffStatus.Changed && item.RelativePath == "ConfigFile/settings.xml"), "변경 파일을 찾지 못함");
        Assert(vm.Differences.Any(item => item.Diff.Status == FileDiffStatus.OnlyInBackup && item.RelativePath == "_bin/lib.dll"), "백업에만 있는 파일을 찾지 못함");
        var onlyCurrent = vm.Differences.First(item => item.Diff.Status == FileDiffStatus.OnlyInCurrent);
        Assert(!onlyCurrent.IsRestorable && !onlyCurrent.IsChecked, "현재에만 있는 파일이 복원 대상으로 체크됨");

        vm.SelectedDiff = vm.Differences.First(item => item.RelativePath == "ConfigFile/settings.xml");
        await WaitFor(() => vm.HasPreviewLines, "줄 미리보기");
        vm.Differences.First(item => item.RelativePath == "ConfigFile/settings.xml").IsChecked = false;
        Assert(vm.CheckedCount == 1 && vm.RestoreSelectedCommand.CanExecute(null), "선택 개수 계산 오류");
        vm.RestoreSelectedCommand.Execute(null);
        await WaitFor(() => vm.HasResult && vm.IsIdle, "선택 복원 완료");
        AssertNoCommandErrors();
        Assert(vm.ResultKind == ChipKind.Success, string.Format("선택 복원 결과: {0}", vm.ResultMessage));
        Assert(File.Exists(env.P("_bin/lib.dll")), "선택한 파일이 복원되지 않음");
        Assert(env.Tree()["ConfigFile/settings.xml"] == modifiedSettingsHash, "선택하지 않은 파일이 바뀜");

        // 확인창에서 취소하면 아무것도 바뀌지 않는다.
        ui.ConfirmAnswer = false;
        var beforeCancel = env.Tree();
        vm.RestoreAllCommand.Execute(null);
        await WaitFor(() => vm.HasResult && vm.IsIdle && vm.ResultKind == ChipKind.Warning, "취소 결과");
        AssertSameTree(beforeCancel, env.Tree(), "취소했는데 파일이 바뀜");

        // 안전 백업 + 전체 복원
        ui.ConfirmAnswer = true;
        vm.AutoBackupBeforeRestore = true;
        Assert(hub.Current.AutoBackupBeforeRestore, "옵션이 설정에 저장되지 않음");
        var backupsBefore = hub.Catalog.GetAll().Count;
        vm.RestoreAllCommand.Execute(null);
        await WaitFor(() => vm.HasResult && vm.IsIdle && vm.ResultKind == ChipKind.Success, "전체 복원 완료");
        AssertNoCommandErrors();
        var restored = env.Tree();
        foreach (var (path, hash) in original) Assert(restored.TryGetValue(path, out var now) && now == hash, string.Format("전체 복원 후 {0} 가 원본과 다름", path));
        Assert(restored.ContainsKey("ConfigFile/new.txt"), "백업에 없는 현재 파일이 삭제됨");
        await WaitFor(() => hub.Catalog.GetAll().Count == backupsBefore + 1, "안전 백업 반영");
        Assert(hub.Catalog.GetAll().Any(item => item.IsSafetyBackup), "안전 백업이 만들어지지 않음");
        Assert(vm.DayBackups.Any(item => item.IsSafetyBackup), "목록에 안전 백업이 나타나지 않음");
    }

    // ───────── 설정 화면 ─────────
    private static async Task TestSettingViewModel()
    {
        using var env = new TestEnv();
        var hub = NewHub(env.Settings);
        var ui = new FakeUi();
        var vm = new SettingViewModel(hub, ui);
        await Task.CompletedTask;

        Assert(!vm.IsDirty && !vm.HasErrors && vm.SelectiveFolders.Count == 2, string.Format("초기 상태 오류 dirty={0} 오류={1}", vm.IsDirty, string.Join("|", vm.Errors)));

        vm.TargetProjectName = string.Empty;
        Assert(vm.IsDirty && vm.HasErrors && !vm.SaveCommand.CanExecute(null), "빈 프로젝트 이름이 허용됨");
        vm.TargetProjectName = "TestProj";
        Assert(!vm.IsDirty && !vm.HasErrors, "원래 값으로 되돌렸는데 변경 상태가 남음");

        vm.RetentionEnabled = true;
        vm.RetentionLatestText = "abc";
        Assert(vm.HasErrors, "숫자가 아닌 보존 개수가 허용됨");
        vm.RetentionLatestText = "5";
        vm.ScheduleEnabled = true;
        vm.ScheduleWeekly = true;
        Assert(vm.Days.First(item => item.Day == DayOfWeek.Monday).IsChecked, "기본 예약 요일(월)이 체크되어 있어야 함");
        vm.Days.First(item => item.Day == DayOfWeek.Monday).IsChecked = false;
        Assert(vm.HasErrors && vm.Errors.Any(item => item.Contains("요일")), "요일 없는 주간 예약이 허용됨");
        vm.Days.First(item => item.Day == DayOfWeek.Friday).IsChecked = true;
        vm.ScheduleTimeText = "7:30";
        Assert(!vm.HasErrors && vm.IsDirty, string.Format("올바른 입력인데 오류: {0}", string.Join("|", vm.Errors)));
        vm.ScheduleTimeText = "25:99";
        Assert(vm.HasErrors, "잘못된 시각이 허용됨");
        vm.ScheduleTimeText = "07:30";

        vm.SaveCommand.Execute(null);
        Assert(!vm.IsDirty && hub.Current.Retention.Enabled && hub.Current.Retention.KeepLatestCount == 5, "저장 후 설정이 반영되지 않음");
        Assert(hub.Current.Schedule.Enabled && hub.Current.Schedule.Frequency == ScheduleFrequency.Weekly
               && hub.Current.Schedule.TimeOfDay == "07:30" && hub.Current.Schedule.DaysOfWeek.SequenceEqual(new[] { DayOfWeek.Friday }), "예약 설정 저장 오류");
        Assert(new SettingsService().Load().Retention.KeepLatestCount == 5, "파일에 저장되지 않음");

        // 선별 폴더: 최소 1개 유지, 절대 경로 추가, 원본 밖 거부
        vm.AddFolderFromPath(env.P("Other"));
        Assert(vm.SelectiveFolders.Contains("Other") && vm.IsDirty, "끌어다 놓은 폴더가 추가되지 않음");
        vm.AddFolderFromPath(env.Root);
        vm.AddFolderFromPath(Path.GetTempPath());
        Assert(vm.SelectiveFolders.Count == 3 && ui.Toasts.Count >= 2, "원본 밖 폴더가 거부되지 않음");
        vm.DiscardCommand.Execute(null);
        Assert(!vm.IsDirty && vm.SelectiveFolders.Count == 2, "되돌리기가 동작하지 않음");
        vm.RemoveFolderCommand.Execute("_bin");
        vm.RemoveFolderCommand.Execute("ConfigFile");
        Assert(vm.SelectiveFolders.Count == 1, "선별 폴더를 0개로 만들 수 있음");

        // 원본 루트 직접 지정/자동 힌트
        vm.DiscardCommand.Execute(null);
        vm.SourceRootPath = env.Prog;
        Assert(vm.SourceHint.Contains("직접 지정"), "원본 루트 안내 문구 오류");
        vm.ClearSourceCommand.Execute(null);
        Assert(!vm.IsDirty && vm.SourceHint.Contains(env.Prog), "자동 원본 루트 계산 오류");
    }

    // ───────── 이력 화면 ─────────
    private static async Task TestHistoryViewModel()
    {
        CaptureCommandErrors();
        using var env = new TestEnv();
        var original = env.Tree();
        var record = await MakeBackup(env);
        var second = await MakeBackup(env, BackupKind.SelectiveFolders, "n");
        env.Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">9</Item><Item name=\"b\">2</Item><Section><Value>y</Value></Section></Config>");

        var hub = NewHub(env.Settings);
        var ui = new FakeUi();
        var vm = new HistoryViewModel(hub, ui);
        await vm.OnShownAsync(null);
        Assert(vm.Xml.Records.Count == 2 && vm.Backups.Rows.Count == 2, "백업 목록이 채워지지 않음");

        // XML 비교(현재 ↔ 백업) → 선택 파일 되돌리기
        vm.Xml.SourceIsCurrent = true;
        vm.Xml.DestinationRecord = vm.Xml.Records.First(item => item.FullPath == record.FullPath);
        vm.Xml.CompareCommand.Execute(null);
        await WaitFor(() => vm.Xml.HasCompared, "XML 비교");
        AssertNoCommandErrors();
        Assert(vm.Xml.ValueGroups.Count == 1 && vm.Xml.ValueGroups[0].Items.Count == 2, string.Format("값 차이 그룹 오류: {0}", vm.Xml.Summary));
        Assert(vm.Xml.CheckedFileCount == 0 && !vm.Xml.ApplyCommand.CanExecute(null), "선택 없이 적용 가능");
        vm.Xml.ValueGroups[0].IsChecked = true;
        Assert(vm.Xml.ApplyCommand.CanExecute(null), "선택했는데 적용 불가");
        vm.Xml.ApplyCommand.Execute(null);
        await WaitFor(() => vm.Xml.HasNoDifferences, "적용 후 재비교");
        AssertNoCommandErrors();
        Assert(env.Tree()["ConfigFile/settings.xml"] == original["ConfigFile/settings.xml"], "XML 이 백업 내용으로 되돌아가지 않음");

        // 백업끼리 비교는 확인용(적용 불가)
        vm.Xml.SourceIsBackup = true;
        vm.Xml.SourceRecord = vm.Xml.Records.First(item => item.FullPath == second.FullPath);
        vm.Xml.DestinationRecord = vm.Xml.Records.First(item => item.FullPath == record.FullPath);
        vm.Xml.CompareCommand.Execute(null);
        await WaitFor(() => !vm.Xml.IsWorking && vm.Xml.HasCompared, "백업↔백업 비교");
        Assert(!vm.Xml.CanApply && !vm.Xml.ApplyCommand.CanExecute(null), "백업끼리 비교에서 적용이 허용됨");

        // 백업 관리: 검증 / 보존 미리보기 / 삭제
        var row = vm.Backups.Rows.First(item => item.Record.FullPath == record.FullPath);
        vm.Backups.VerifyCommand.Execute(row);
        await WaitFor(() => row.VerifyText.Length > 0 && !row.IsVerifying, "무결성 검사");
        Assert(row.VerifyKind == ChipKind.Success, string.Format("검증 결과 오류: {0}", row.VerifyText));

        hub.UpdateSettings(settings => { settings.Retention.Enabled = true; settings.Retention.KeepLatestCount = 1; });
        vm.Backups.PreviewRetentionCommand.Execute(null);
        Assert(vm.Backups.RetentionText.Contains("정리 대상 1개"), string.Format("보존 미리보기 오류: {0}", vm.Backups.RetentionText));

        ui.ConfirmAnswer = false;
        vm.Backups.DeleteCommand.Execute(row);
        await Task.Delay(150);
        Assert(File.Exists(record.FullPath), "확인에서 취소했는데 삭제됨");
        ui.ConfirmAnswer = true;
        vm.Backups.DeleteCommand.Execute(row);
        await WaitFor(() => !File.Exists(record.FullPath), "백업 삭제");
        await WaitFor(() => vm.Backups.Rows.Count == 1, "목록 갱신");

        // 로그 탭
        hub.Log.LogError("테스트 오류 항목", null, "VmTest");
        vm.Tab = HistoryTab.Log;
        Assert(vm.Log.Rows.Count > 0, "로그가 비어 있음");
        vm.Log.Level = "오류";
        Assert(vm.Log.Rows.Count > 0 && vm.Log.Rows.All(item => item.Kind == ChipKind.Danger), "오류 필터 동작 오류");
        vm.Log.Search = "VmTest";
        Assert(vm.Log.Rows.Count == 1, "검색 필터 동작 오류");
        vm.Log.Search = "존재하지않는검색어";
        Assert(vm.Log.Rows.Count == 0 && !vm.Log.HasRows, "빈 검색 결과 처리 오류");
    }

    // ───────── 메인 창(이동/대화상자/토스트) ─────────
    private static async Task TestMainViewModel()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env);
        var hub = NewHub(env.Settings);
        var vm = new MainViewModel(hub);

        Assert(vm.CurrentPage is DashboardViewModel && vm.CurrentPageId == PageId.Dashboard, "시작 화면이 대시보드가 아님");
        await vm.NavigateAsync(PageId.Recovery, record);
        Assert(vm.CurrentPage is RecoveryViewModel recovery && recovery.SelectedRecord?.FullPath == record.FullPath && vm.CurrentPageId == PageId.Recovery, "다른 화면에서 넘긴 백업이 선택되지 않음");

        var confirm = vm.ConfirmAsync("제목", "내용", danger: true);
        Assert(vm.HasDialog && vm.Dialog!.IsDanger && !confirm.IsCompleted, "대화상자가 표시되지 않음");
        vm.ConfirmDialogCommand.Execute(null);
        Assert(await confirm && !vm.HasDialog, "확인 결과 전달 오류");
        var second = vm.ConfirmAsync("제목2", "내용");
        vm.CancelDialogCommand.Execute(null);
        Assert(!await second, "취소 결과 전달 오류");

        vm.ShowToast("안녕", ToastKind.Success);
        Assert(vm.Toasts.Count == 1 && vm.Toasts[0].Message == "안녕", "토스트 표시 오류");

        using (hub.BeginOperation("테스트"))
            Assert(vm.IsBusy && vm.BusyText.Contains("테스트"), "작업 중 표시가 반영되지 않음");
        Assert(!vm.IsBusy, "작업 종료 후에도 작업 중으로 표시됨");
        Assert(vm.ProjectName == "TestProj", "프로젝트 이름 표시 오류");
    }
}
