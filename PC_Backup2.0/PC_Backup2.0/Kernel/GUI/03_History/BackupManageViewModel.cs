using System.Collections.ObjectModel;
using System.Windows.Input;
using PC_Backup2.Services;

namespace PC_Backup2;

/// <summary>백업 관리 목록의 한 줄: 백업 + 무결성 검사 상태.</summary>
public sealed class BackupRow : ViewModelBase
{
    private bool m_bIsVerifying;
    private int m_iPercent;
    private string m_sVerifyText = string.Empty;
    private ChipKind m_eVerifyKind = ChipKind.Neutral;

    public BackupRow(BackupRecord record) { Record = record; }

    public BackupRecord Record { get; }
    public bool IsVerifying { get => m_bIsVerifying; set => SetProperty(ref m_bIsVerifying, value); }
    public int Percent { get => m_iPercent; set => SetProperty(ref m_iPercent, value); }
    public string VerifyText { get => m_sVerifyText; set { if (SetProperty(ref m_sVerifyText, value)) OnPropertyChanged(nameof(HasVerifyText)); } }
    public bool HasVerifyText => m_sVerifyText.Length > 0;
    public ChipKind VerifyKind { get => m_eVerifyKind; set => SetProperty(ref m_eVerifyKind, value); }
}

/// <summary>이력 화면의 "백업 관리" 탭: 목록, 무결성 검사, 삭제, 보존 정책 미리보기·적용.</summary>
public sealed class BackupManageViewModel : ViewModelBase
{
    private readonly ServiceHub m_oHub;
    private readonly IUiServices m_oUi;
    private string m_sRetentionText = string.Empty;
    private IReadOnlyList<BackupRecord> m_oVictims = Array.Empty<BackupRecord>();
    private bool m_bBusy;

    public ObservableCollection<BackupRow> Rows { get; } = new();
    public ICommand VerifyCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand PreviewRetentionCommand { get; }
    public ICommand ApplyRetentionCommand { get; }
    public ICommand OpenRootCommand { get; }

    public BackupManageViewModel(ServiceHub hub, IUiServices ui)
    {
        m_oHub = hub;
        m_oUi = ui;
        VerifyCommand = new AsyncRelayCommand(parameter => VerifyAsync(parameter as BackupRow));
        DeleteCommand = new AsyncRelayCommand(parameter => DeleteAsync(parameter as BackupRow));
        OpenCommand = new RelayCommand(parameter => { if (parameter is BackupRow row) m_oUi.OpenInExplorer(row.Record.FullPath); });
        RestoreCommand = new RelayCommand(parameter => { if (parameter is BackupRow row) _ = m_oUi.NavigateAsync(PageId.Recovery, row.Record); });
        PreviewRetentionCommand = new RelayCommand(PreviewRetention);
        ApplyRetentionCommand = new AsyncRelayCommand(ApplyRetentionAsync, () => m_oVictims.Count > 0 && !m_bBusy);
        OpenRootCommand = new RelayCommand(() => m_oUi.OpenInExplorer(m_oHub.Current.BackupRootPath));
    }

    public string RetentionText { get => m_sRetentionText; private set => SetProperty(ref m_sRetentionText, value); }
    public bool HasRows => Rows.Count > 0;
    public string SummaryText => Rows.Count == 0
        ? "백업이 없습니다"
        : string.Format("백업 {0:N0}개 · 합계 {1}", Rows.Count, ByteFormat.Format(Rows.Where(row => row.Record.SizeBytes >= 0).Sum(row => row.Record.SizeBytes)));

    // [Claude - 2026.12.17] 카탈로그 기준으로 목록 다시 만들기(검사 결과는 같은 경로면 유지)
    public void Reload()
    {
        var previous = Rows.ToDictionary(row => row.Record.FullPath, StringComparer.OrdinalIgnoreCase);
        Rows.Clear();
        foreach (var record in m_oHub.Catalog.GetAll().OrderByDescending(item => item.CreatedAt))
        {
            var row = new BackupRow(record);
            if (previous.TryGetValue(record.FullPath, out var old)) { row.VerifyText = old.VerifyText; row.VerifyKind = old.VerifyKind; }
            Rows.Add(row);
        }
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(SummaryText));
        PreviewRetention();
    }

    private async Task VerifyAsync(BackupRow? row)
    {
        if (row is null || row.IsVerifying) return;
        row.IsVerifying = true;
        row.Percent = 0;
        row.VerifyText = string.Empty;
        try
        {
            using (m_oHub.BeginOperation("무결성 검사"))
            {
                var progress = new Progress<OperationProgress>(value => row.Percent = value.Percent);
                var result = await m_oHub.Backup.VerifyAsync(row.Record, progress);
                m_oHub.Log.LogResult("Verify", result);
                row.VerifyKind = result.Status switch
                {
                    OperationStatus.Success => ChipKind.Success,
                    OperationStatus.PartialSuccess => ChipKind.Info,
                    OperationStatus.Canceled => ChipKind.Warning,
                    _ => ChipKind.Danger
                };
                row.VerifyText = result.Status switch
                {
                    OperationStatus.Success => "검증 통과",
                    OperationStatus.PartialSuccess => "읽기 가능 · 해시 정보 없음",
                    OperationStatus.Canceled => "취소됨",
                    _ => "검증 실패"
                };
                if (!result.Succeeded) await m_oUi.AlertAsync("무결성 검사 결과", result.Message, ToastKind.Error);
                else m_oUi.ShowToast(result.Message, result.Status == OperationStatus.Success ? ToastKind.Success : ToastKind.Info);
            }
        }
        finally { row.IsVerifying = false; }
    }

    private async Task DeleteAsync(BackupRow? row)
    {
        if (row is null) return;
        var ok = await m_oUi.ConfirmAsync("백업을 삭제할까요?",
            string.Format("{0}\n\n삭제하면 되돌릴 수 없습니다.", row.Record.FileName), "삭제", "취소", danger: true);
        if (!ok) return;
        try
        {
            RetentionService.DeleteBackup(row.Record, m_oHub.Current.BackupRootPath);
            m_oHub.Log.LogInfo(string.Format("백업을 삭제했습니다: {0}", row.Record.FileName), "Delete");
            await m_oHub.RefreshCatalogAsync();
            m_oUi.ShowToast("백업을 삭제했습니다.", ToastKind.Success);
        }
        catch (Exception exception)
        {
            m_oHub.Log.LogError("백업 삭제 실패", exception, "Delete");
            await m_oUi.AlertAsync("삭제하지 못했습니다", exception.Message, ToastKind.Error);
        }
    }

    // [Claude - 2026.12.17] 보존 정책으로 지워질 백업 미리보기
    private void PreviewRetention()
    {
        var policy = m_oHub.Current.Retention;
        if (!policy.Enabled)
        {
            m_oVictims = Array.Empty<BackupRecord>();
            RetentionText = "보존 정책이 꺼져 있습니다. 환경 설정에서 켜면 백업 성공 뒤 오래된 백업이 자동으로 정리됩니다.";
            CommandManager.InvalidateRequerySuggested();
            return;
        }

        m_oVictims = RetentionService.Plan(m_oHub.Catalog.GetAll(), policy, DateTime.Now);
        RetentionText = m_oVictims.Count == 0
            ? "정리할 백업이 없습니다. 현재 정책 안에서 모두 보존됩니다."
            : string.Format("정리 대상 {0}개 · 확보 {1} (가장 최근 백업은 항상 보존)",
                m_oVictims.Count, ByteFormat.Format(m_oVictims.Where(item => item.SizeBytes >= 0).Sum(item => item.SizeBytes)));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyRetentionAsync()
    {
        PreviewRetention();
        if (m_oVictims.Count == 0) return;
        var ok = await m_oUi.ConfirmAsync("오래된 백업을 정리할까요?",
            string.Format("{0}\n\n정리하면 되돌릴 수 없습니다.", RetentionText), "정리", "취소", danger: true);
        if (!ok) return;
        m_bBusy = true;
        try
        {
            var result = await Task.Run(() => RetentionService.Apply(m_oVictims, m_oHub.Current.BackupRootPath));
            m_oHub.Log.LogInfo(string.Format("보존 정책 적용: {0}개 삭제, {1} 확보", result.DeletedCount, ByteFormat.Format(result.FreedBytes)), "Retention");
            await m_oHub.RefreshCatalogAsync();
            m_oUi.ShowToast(string.Format("{0}개 백업을 정리했습니다. ({1} 확보)", result.DeletedCount, ByteFormat.Format(result.FreedBytes)),
                result.Errors.Count == 0 ? ToastKind.Success : ToastKind.Warning);
        }
        finally { m_bBusy = false; }
    }
}
