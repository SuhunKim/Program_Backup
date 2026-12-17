using System.Collections.ObjectModel;
using System.Windows.Input;
using PC_Backup2.Services;

namespace PC_Backup2;

/// <summary>XML 파일 하나에 속한 차이 묶음. 체크하면 그 파일 전체가 적용 대상이 된다.</summary>
public sealed class XmlFileGroup : ViewModelBase
{
    private bool m_bIsChecked;

    public XmlFileGroup(string relativePath, IReadOnlyList<XmlDifference> items, bool allowApply)
    {
        RelativeFilePath = relativePath;
        Items = items;
        Kind = items[0].Kind;
        // 현재에만 있는 파일은 백업에 내용이 없어 적용할 수 없고, 백업끼리 비교할 때는 확인용이라 적용 자체가 없다.
        IsApplicable = allowApply && Kind != XmlDifferenceKind.ExistsOnlyInCurrent;
    }

    public string RelativeFilePath { get; }
    public IReadOnlyList<XmlDifference> Items { get; }
    public XmlDifferenceKind Kind { get; }
    public bool IsApplicable { get; }
    public bool IsChecked { get => m_bIsChecked; set => SetProperty(ref m_bIsChecked, value && IsApplicable); }

    public string Summary => Kind switch
    {
        XmlDifferenceKind.ValueChanged => string.Format("값 {0}개 다름", Items.Count),
        XmlDifferenceKind.ExistsOnlyInBackup => "백업에만 있는 파일",
        _ => "현재에만 있는 파일"
    };
}

/// <summary>이력 화면의 "XML 비교" 탭: 설정 XML 값을 현재↔백업 또는 백업↔백업으로 비교하고 선택한 파일을 백업 내용으로 되돌린다.</summary>
public sealed class XmlCompareViewModel : ViewModelBase
{
    private readonly ServiceHub m_oHub;
    private readonly IUiServices m_oUi;
    private bool m_bSourceIsCurrent = true;
    private BackupRecord? m_oSourceRecord;
    private BackupRecord? m_oDestinationRecord;
    private bool m_bIsWorking;
    private bool m_bHasCompared;
    private string m_sSummary = string.Empty;
    private bool m_bAppliedCurrent = true;
    private CancellationTokenSource? m_oCts;

    public ObservableCollection<BackupRecord> Records { get; } = new();
    public ObservableCollection<XmlFileGroup> ValueGroups { get; } = new();
    public ObservableCollection<XmlFileGroup> FileGroups { get; } = new();
    public ProgressTracker Progress { get; } = new();

    public ICommand CompareCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand UncheckAllCommand { get; }
    public ICommand BackupNowCommand { get; }

    public XmlCompareViewModel(ServiceHub hub, IUiServices ui)
    {
        m_oHub = hub;
        m_oUi = ui;
        CompareCommand = new AsyncRelayCommand(CompareAsync, () => !m_bIsWorking && m_oDestinationRecord is not null);
        ApplyCommand = new AsyncRelayCommand(ApplyAsync, () => !m_bIsWorking && m_bAppliedCurrent && CheckedFileCount > 0);
        CancelCommand = new RelayCommand(() => m_oCts?.Cancel(), () => m_bIsWorking);
        CheckAllCommand = new RelayCommand(() => SetAll(true));
        UncheckAllCommand = new RelayCommand(() => SetAll(false));
        BackupNowCommand = new RelayCommand(() => _ = m_oUi.NavigateAsync(PageId.Backup));
    }

    public bool SourceIsCurrent
    {
        get => m_bSourceIsCurrent;
        set { if (SetProperty(ref m_bSourceIsCurrent, value)) OnPropertyChanged(nameof(SourceIsBackup)); }
    }

    public bool SourceIsBackup
    {
        get => !m_bSourceIsCurrent;
        set { if (value) SourceIsCurrent = false; else SourceIsCurrent = true; }
    }

    public BackupRecord? SourceRecord { get => m_oSourceRecord; set => SetProperty(ref m_oSourceRecord, value); }
    public BackupRecord? DestinationRecord { get => m_oDestinationRecord; set => SetProperty(ref m_oDestinationRecord, value); }
    public bool IsWorking { get => m_bIsWorking; private set { if (SetProperty(ref m_bIsWorking, value)) OnPropertyChanged(nameof(IsIdle)); } }
    public bool IsIdle => !m_bIsWorking;
    public bool HasCompared { get => m_bHasCompared; private set => SetProperty(ref m_bHasCompared, value); }
    public string Summary { get => m_sSummary; private set => SetProperty(ref m_sSummary, value); }
    public bool HasNoDifferences => m_bHasCompared && ValueGroups.Count == 0 && FileGroups.Count == 0;
    public bool HasValueGroups => ValueGroups.Count > 0;
    public bool HasFileGroups => FileGroups.Count > 0;
    public bool CanApply => m_bAppliedCurrent;
    public bool HasRecords => Records.Count > 0;
    public string LeftLabel => m_bAppliedCurrent ? "현재" : "기준 백업";
    public int CheckedFileCount => ValueGroups.Count(group => group.IsChecked) + FileGroups.Count(group => group.IsChecked);
    public string ApplyText => string.Format("선택한 {0}개 파일을 백업 내용으로 되돌리기", CheckedFileCount);

    // [Claude - 2026.12.17] 백업 목록 갱신(선택은 같은 경로면 유지)
    public void ReloadRecords()
    {
        var sourcePath = m_oSourceRecord?.FullPath;
        var destinationPath = m_oDestinationRecord?.FullPath;
        Records.Clear();
        foreach (var record in m_oHub.Catalog.GetAll().OrderByDescending(item => item.CreatedAt)) Records.Add(record);
        SourceRecord = Records.FirstOrDefault(item => item.FullPath == sourcePath) ?? Records.Skip(1).FirstOrDefault() ?? Records.FirstOrDefault();
        DestinationRecord = Records.FirstOrDefault(item => item.FullPath == destinationPath) ?? Records.FirstOrDefault();
        OnPropertyChanged(nameof(HasRecords));
    }

    private void SetAll(bool value)
    {
        foreach (var group in ValueGroups.Concat(FileGroups)) group.IsChecked = value;
        RefreshChecked();
    }

    private void RefreshChecked()
    {
        OnPropertyChanged(nameof(CheckedFileCount));
        OnPropertyChanged(nameof(ApplyText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Watch(XmlFileGroup group) =>
        group.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(XmlFileGroup.IsChecked)) RefreshChecked(); };

    // [Claude - 2026.12.17] XML 값 비교 실행
    private async Task CompareAsync()
    {
        var destination = m_oDestinationRecord;
        if (destination is null) return;
        var source = m_bSourceIsCurrent ? null : m_oSourceRecord;
        if (!m_bSourceIsCurrent && source is null)
        {
            await m_oUi.AlertAsync("기준 백업을 선택하세요", "백업끼리 비교하려면 기준이 될 백업을 골라야 합니다.", ToastKind.Warning);
            return;
        }
        if (source is not null && string.Equals(source.FullPath, destination.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            await m_oUi.AlertAsync("같은 백업입니다", "기준과 비교 대상이 같은 백업입니다. 서로 다른 백업을 고르세요.", ToastKind.Warning);
            return;
        }
        var errors = m_oHub.Current.Validate(false);
        if (errors.Count > 0)
        {
            await m_oUi.AlertAsync("설정을 확인하세요", string.Join("\n", errors), ToastKind.Warning);
            return;
        }

        m_bAppliedCurrent = source is null;
        m_oCts = new CancellationTokenSource();
        IsWorking = true;
        Progress.Start("XML 파일을 비교하는 중");
        try
        {
            using (m_oHub.BeginOperation("XML 비교"))
            {
                var list = await m_oHub.Xml.CompareAsync(m_oHub.Current, source, destination, new Progress<OperationProgress>(Progress.Report), m_oCts.Token);
                ValueGroups.Clear();
                FileGroups.Clear();
                foreach (var group in list.GroupBy(item => item.RelativeFilePath, StringComparer.OrdinalIgnoreCase))
                {
                    var items = group.ToList();
                    var model = new XmlFileGroup(group.Key, items, m_bAppliedCurrent);
                    Watch(model);
                    (model.Kind == XmlDifferenceKind.ValueChanged ? ValueGroups : FileGroups).Add(model);
                }
                HasCompared = true;
                var valueCount = list.Count(item => item.Kind == XmlDifferenceKind.ValueChanged);
                Summary = list.Count == 0
                    ? "차이가 없습니다. 두 쪽의 설정 값이 모두 같습니다."
                    : string.Format("값이 다른 파일 {0}개 ({1}개 항목) · 한쪽에만 있는 파일 {2}개", ValueGroups.Count, valueCount, FileGroups.Count);
                OnPropertyChanged(nameof(HasNoDifferences));
                OnPropertyChanged(nameof(HasValueGroups));
                OnPropertyChanged(nameof(HasFileGroups));
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(LeftLabel));
                RefreshChecked();
            }
        }
        catch (OperationCanceledException)
        {
            m_oUi.ShowToast("비교를 취소했습니다.", ToastKind.Warning);
        }
        catch (Exception exception)
        {
            m_oHub.Log.LogError("XML 비교 실패", exception, "XmlCompare");
            await m_oUi.AlertAsync("비교하지 못했습니다", exception.Message, ToastKind.Error);
        }
        finally
        {
            Progress.Finish();
            IsWorking = false;
            m_oCts?.Dispose();
            m_oCts = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // [Claude - 2026.12.17] 선택한 XML 파일을 백업 내용으로 되돌리기(옵션: 먼저 안전 백업)
    private async Task ApplyAsync()
    {
        var destination = m_oDestinationRecord;
        if (destination is null || !m_bAppliedCurrent) return;
        var selected = ValueGroups.Concat(FileGroups).Where(group => group.IsChecked).SelectMany(group => group.Items).ToList();
        if (selected.Count == 0) return;
        var fileCount = ValueGroups.Concat(FileGroups).Count(group => group.IsChecked);

        var settings = m_oHub.Current.Snapshot();
        var message = string.Format("선택한 {0}개 파일을 \"{1}\" 백업의 내용으로 통째로 바꿉니다.\n현재 파일의 다른 값도 함께 되돌아갑니다.{2}",
            fileCount, destination.DateTimeText,
            settings.AutoBackupBeforeRestore ? "\n\n먼저 현재 상태를 안전 백업으로 보관합니다." : string.Empty);
        if (!await m_oUi.ConfirmAsync("설정 파일을 되돌릴까요?", message, "되돌리기", "취소", danger: true)) return;

        m_oCts = new CancellationTokenSource();
        IsWorking = true;
        Progress.Start("준비하는 중");
        try
        {
            using (m_oHub.BeginOperation("XML 적용"))
            {
                if (settings.AutoBackupBeforeRestore)
                {
                    var segment = new Progress<OperationProgress>(value => Progress.Report(value with { Percent = value.Percent * 60 / 100 }));
                    var (safety, _) = await m_oHub.Backup.CreateAsync(settings, BackupKind.FullZip, "autosafety", segment, m_oCts.Token);
                    m_oHub.Log.LogResult("SafetyBackup", safety);
                    if (!safety.Succeeded)
                    {
                        var go = await m_oUi.ConfirmAsync("안전 백업에 실패했습니다", string.Format("{0}\n\n안전 백업 없이 계속할까요?", safety.Message), "계속", "취소", danger: true);
                        if (!go) return;
                    }
                }

                Progress.Report(new OperationProgress(60, "설정 파일을 되돌리는 중"));
                var result = await m_oHub.Xml.ApplySelectedAsync(settings, destination, selected,
                    new Progress<OperationProgress>(value => Progress.Report(value with { Percent = 60 + value.Percent * 40 / 100 })), m_oCts.Token);
                m_oHub.Log.LogResult("XmlApply", result);
                await m_oHub.RefreshCatalogAsync();
                if (result.Succeeded)
                {
                    m_oUi.ShowToast(result.Message, ToastKind.Success);
                    IsWorking = false;
                    await CompareAsync();
                }
                else await m_oUi.AlertAsync(result.IsCanceled ? "취소했습니다" : "되돌리지 못했습니다", result.Message, result.IsCanceled ? ToastKind.Warning : ToastKind.Error);
            }
        }
        catch (Exception exception)
        {
            m_oHub.Log.LogError("XML 적용 실패", exception, "XmlApply");
            await m_oUi.AlertAsync("되돌리지 못했습니다", exception.Message, ToastKind.Error);
        }
        finally
        {
            Progress.Finish();
            IsWorking = false;
            m_oCts?.Dispose();
            m_oCts = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
