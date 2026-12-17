using System.Windows.Input;

namespace PC_Backup2;

public sealed class BackupViewModel : PageViewModel
{
    private BackupKind m_eKind = BackupKind.FullZip;
    private string m_sNameSuffix = string.Empty;
    private string m_sEstimateText = "계산 중…";
    private string m_sEstimateWarning = string.Empty;
    private string m_sSettingsError = string.Empty;
    private bool m_bIsRunning;
    private bool m_bHasResult;
    private ChipKind m_eResultKind = ChipKind.Success;
    private string m_sResultTitle = string.Empty;
    private string m_sResultMessage = string.Empty;
    private BackupRecord? m_oLastRecord;
    private CancellationTokenSource? m_oCts;
    private CancellationTokenSource? m_oEstimateCts;

    public override string Title => "백업";
    public override string Subtitle => "지금 상태를 안전하게 보관합니다";

    public ProgressTracker Progress { get; } = new();
    public ICommand StartCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand RestoreLastCommand { get; }
    public ICommand OpenSettingCommand { get; }
    public ICommand DismissResultCommand { get; }

    public BackupViewModel(Services.ServiceHub hub, IUiServices ui) : base(hub, ui)
    {
        StartCommand = new AsyncRelayCommand(StartAsync, () => !m_bIsRunning && !HasSettingsError);
        CancelCommand = new RelayCommand(() => m_oCts?.Cancel(), () => m_bIsRunning);
        OpenFolderCommand = new RelayCommand(() => Ui.OpenInExplorer(m_oLastRecord?.FullPath ?? Hub.Current.BackupRootPath));
        RestoreLastCommand = new RelayCommand(() => { if (m_oLastRecord is not null) _ = Ui.NavigateAsync(PageId.Recovery, m_oLastRecord); }, () => m_oLastRecord is not null);
        OpenSettingCommand = new RelayCommand(() => _ = Ui.NavigateAsync(PageId.Setting));
        DismissResultCommand = new RelayCommand(() => HasResult = false);
        Hub.SettingsChanged += (_, _) => RunOnUi(() => _ = RefreshAsync());
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public bool IsFullZip
    {
        get => m_eKind == BackupKind.FullZip;
        set { if (value) SetKind(BackupKind.FullZip); }
    }

    public bool IsSelective
    {
        get => m_eKind == BackupKind.SelectiveFolders;
        set { if (value) SetKind(BackupKind.SelectiveFolders); }
    }

    private void SetKind(BackupKind kind)
    {
        if (m_eKind == kind) return;
        m_eKind = kind;
        OnPropertyChanged(nameof(IsFullZip));
        OnPropertyChanged(nameof(IsSelective));
        OnPropertyChanged(nameof(FileNamePreview));
        _ = RefreshEstimateAsync();
    }

    public string NameSuffix
    {
        get => m_sNameSuffix;
        set { if (SetProperty(ref m_sNameSuffix, value)) OnPropertyChanged(nameof(FileNamePreview)); }
    }

    public string FileNamePreview => Services.BackupService.PreviewFileName(m_sNameSuffix, m_eKind);
    public string TargetName => string.IsNullOrWhiteSpace(Hub.Current.TargetProjectName) ? "(미설정)" : Hub.Current.TargetProjectName;
    public string SourceText => string.IsNullOrWhiteSpace(Hub.Current.ExecutablePath) ? "(미설정)" : Hub.Current.GetSourceRoot();
    public string BackupRootText => string.IsNullOrWhiteSpace(Hub.Current.BackupRootPath) ? "(미설정)" : Hub.Current.BackupRootPath;
    public string SelectiveText => string.Join(" · ", Hub.Current.GetSelectiveFolderNames());

    public string EstimateText { get => m_sEstimateText; private set => SetProperty(ref m_sEstimateText, value); }
    public string EstimateWarning { get => m_sEstimateWarning; private set { if (SetProperty(ref m_sEstimateWarning, value)) OnPropertyChanged(nameof(HasEstimateWarning)); } }
    public bool HasEstimateWarning => m_sEstimateWarning.Length > 0;
    public string SettingsError { get => m_sSettingsError; private set { if (SetProperty(ref m_sSettingsError, value)) OnPropertyChanged(nameof(HasSettingsError)); } }
    public bool HasSettingsError => m_sSettingsError.Length > 0;
    public bool IsRunning { get => m_bIsRunning; private set { if (SetProperty(ref m_bIsRunning, value)) OnPropertyChanged(nameof(IsIdle)); } }
    public bool IsIdle => !m_bIsRunning;
    public bool HasResult { get => m_bHasResult; private set => SetProperty(ref m_bHasResult, value); }
    public ChipKind ResultKind { get => m_eResultKind; private set => SetProperty(ref m_eResultKind, value); }
    public string ResultTitle { get => m_sResultTitle; private set => SetProperty(ref m_sResultTitle, value); }
    public string ResultMessage { get => m_sResultMessage; private set => SetProperty(ref m_sResultMessage, value); }
    public bool CanRestoreLast => m_oLastRecord is not null;

    public override Task OnShownAsync(object? parameter) => RefreshAsync();

    private async Task RefreshAsync()
    {
        var errors = Hub.Current.Validate();
        SettingsError = string.Join("\n", errors);
        OnPropertyChanged(nameof(TargetName));
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(BackupRootText));
        OnPropertyChanged(nameof(SelectiveText));
        OnPropertyChanged(nameof(FileNamePreview));
        await RefreshEstimateAsync();
    }

    /// <summary>백업 대상의 파일 수·용량과 저장 공간을 미리 계산한다. 종류를 바꾸면 이전 계산은 취소한다.</summary>
    // [Claude - 2026.12.17] 예상 용량/여유 공간 계산
    private async Task RefreshEstimateAsync()
    {
        m_oEstimateCts?.Cancel();
        var cts = new CancellationTokenSource();
        m_oEstimateCts = cts;
        EstimateText = "계산 중…";
        EstimateWarning = string.Empty;
        if (HasSettingsError)
        {
            EstimateText = "설정을 완료하면 예상 용량이 표시됩니다";
            return;
        }

        try
        {
            var estimate = await Hub.Backup.EstimateAsync(Hub.Current, m_eKind, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (estimate.HasError)
            {
                EstimateText = "예상 용량을 계산하지 못했습니다";
                EstimateWarning = estimate.Error;
                return;
            }
            EstimateText = string.Format("파일 {0:N0}개 · {1}", estimate.FileCount, ByteFormat.Format(estimate.TotalBytes));
            if (estimate.FreeBytes >= 0 && estimate.FreeBytes < estimate.TotalBytes + 100L * 1024 * 1024)
                EstimateWarning = string.Format("저장 공간이 부족할 수 있습니다. 여유 공간 {0}", ByteFormat.Format(estimate.FreeBytes));
            else if (estimate.FreeBytes >= 0)
                EstimateText = string.Format("{0} · 여유 공간 {1}", EstimateText, ByteFormat.Format(estimate.FreeBytes));
        }
        catch (OperationCanceledException) { }
    }

    // [Claude - 2026.12.17] 백업 실행: 작업 표시 → 서비스 호출 → 목록 갱신 → 결과 배너
    private async Task StartAsync()
    {
        var errors = Hub.Current.Validate();
        if (errors.Count > 0)
        {
            SettingsError = string.Join("\n", errors);
            return;
        }

        var kind = m_eKind;
        var suffix = m_sNameSuffix;
        HasResult = false;
        IsRunning = true;
        m_oCts = new CancellationTokenSource();
        Progress.Start("준비하는 중");
        var progress = new Progress<OperationProgress>(Progress.Report);
        try
        {
            using (Hub.BeginOperation("백업"))
            {
                var (result, record) = await Hub.Backup.CreateAsync(Hub.Current, kind, suffix, progress, m_oCts.Token);
                Hub.Log.LogResult("Backup", result);
                if (record is not null) m_oLastRecord = record;
                await Hub.RefreshCatalogAsync();
                ShowResult(result, record);
            }
        }
        finally
        {
            Progress.Finish();
            IsRunning = false;
            m_oCts?.Dispose();
            m_oCts = null;
            OnPropertyChanged(nameof(CanRestoreLast));
        }
    }

    private void ShowResult(OperationResult result, BackupRecord? record)
    {
        if (result.Succeeded && record is not null)
        {
            ResultKind = ChipKind.Success;
            ResultTitle = "백업이 완료되었습니다";
            ResultMessage = string.Format("{0}\n{1} · {2} · 소요 {3}", record.FileName, record.KindText, record.SizeText, ProgressTracker.Format(Progress.Elapsed));
            Ui.ShowToast("백업을 완료했습니다.", ToastKind.Success);
        }
        else if (result.IsCanceled)
        {
            ResultKind = ChipKind.Warning;
            ResultTitle = "백업을 취소했습니다";
            ResultMessage = "만들던 파일은 정리되었고, 기존 백업은 그대로입니다.";
        }
        else
        {
            ResultKind = ChipKind.Danger;
            ResultTitle = "백업에 실패했습니다";
            ResultMessage = result.Message;
            Ui.ShowToast("백업에 실패했습니다. 자세한 내용은 결과 안내를 확인하세요.", ToastKind.Error);
        }
        HasResult = true;
        OnPropertyChanged(nameof(CanRestoreLast));
    }
}
