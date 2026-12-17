using System.Windows.Input;

namespace PC_Backup2;

public enum HistoryTab
{
    Xml,
    Log,
    Backups
}

/// <summary>이력·비교 화면: 세 개의 탭(XML 비교, 작업 로그, 백업 관리)을 묶는다.</summary>
public sealed class HistoryViewModel : PageViewModel
{
    private HistoryTab m_eTab = HistoryTab.Xml;

    public override string Title => "이력 · 비교";
    public override string Subtitle => "설정 변화와 작업 기록을 확인합니다";

    public XmlCompareViewModel Xml { get; }
    public LogViewModel Log { get; }
    public BackupManageViewModel Backups { get; }
    public ICommand ShowTabCommand { get; }

    public HistoryViewModel(Services.ServiceHub hub, IUiServices ui) : base(hub, ui)
    {
        Xml = new XmlCompareViewModel(hub, ui);
        Log = new LogViewModel(hub, ui);
        Backups = new BackupManageViewModel(hub, ui);
        ShowTabCommand = new RelayCommand(parameter => { if (parameter is HistoryTab tab) Tab = tab; });
        Hub.CatalogChanged += (_, _) => UiThread.Run(() => { Xml.ReloadRecords(); Backups.Reload(); });
    }

    public HistoryTab Tab
    {
        get => m_eTab;
        set
        {
            if (!SetProperty(ref m_eTab, value)) return;
            OnPropertyChanged(nameof(IsXmlTab));
            OnPropertyChanged(nameof(IsLogTab));
            OnPropertyChanged(nameof(IsBackupsTab));
            if (value == HistoryTab.Log) Log.Reload();
        }
    }

    public bool IsXmlTab { get => m_eTab == HistoryTab.Xml; set { if (value) Tab = HistoryTab.Xml; } }
    public bool IsLogTab { get => m_eTab == HistoryTab.Log; set { if (value) Tab = HistoryTab.Log; } }
    public bool IsBackupsTab { get => m_eTab == HistoryTab.Backups; set { if (value) Tab = HistoryTab.Backups; } }

    public override async Task OnShownAsync(object? parameter)
    {
        Xml.ReloadRecords();
        Backups.Reload();
        if (m_eTab == HistoryTab.Log) Log.Reload();
        await Hub.RefreshCatalogAsync();
    }
}
