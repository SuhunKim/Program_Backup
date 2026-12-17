using System.Collections.ObjectModel;
using System.Windows.Input;

namespace PC_Backup2;

/// <summary>작업 로그 한 줄(화면 표시용).</summary>
public sealed class LogRow
{
    public LogRow(LogEntry entry)
    {
        Entry = entry;
        Kind = entry.Level.ToUpperInvariant() switch
        {
            "ERROR" => ChipKind.Danger,
            "WARN" => ChipKind.Warning,
            _ => ChipKind.Neutral
        };
    }

    public LogEntry Entry { get; }
    public ChipKind Kind { get; }
    public string TimestampText => Entry.TimestampText;
    public string LevelText => Entry.Level.ToUpperInvariant() switch { "ERROR" => "오류", "WARN" => "경고", _ => "정보" };
    public string Operation => Entry.Operation;
    public string Message => Entry.Message;
}

/// <summary>이력 화면의 "작업 로그" 탭: 최근 로그 조회·검색·수준 필터·진단 파일 내보내기.</summary>
public sealed class LogViewModel : ViewModelBase
{
    private readonly Services.ServiceHub m_oHub;
    private readonly IUiServices m_oUi;
    private List<LogRow> m_oAll = new();
    private string m_sSearch = string.Empty;
    private string m_sLevel = "전체";

    public ObservableCollection<LogRow> Rows { get; } = new();
    public IReadOnlyList<string> Levels { get; } = new[] { "전체", "오류", "경고", "정보" };
    public ICommand ReloadCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public LogViewModel(Services.ServiceHub hub, IUiServices ui)
    {
        m_oHub = hub;
        m_oUi = ui;
        ReloadCommand = new RelayCommand(Reload);
        ExportCommand = new AsyncRelayCommand(ExportAsync);
        OpenFolderCommand = new RelayCommand(() => m_oUi.OpenInExplorer(AppPaths.LogRoot));
    }

    public string Search
    {
        get => m_sSearch;
        set { if (SetProperty(ref m_sSearch, value)) Apply(); }
    }

    public string Level
    {
        get => m_sLevel;
        set { if (SetProperty(ref m_sLevel, value)) Apply(); }
    }

    public string CountText => string.Format("{0:N0}건 표시 / 최근 {1:N0}건 중", Rows.Count, m_oAll.Count);
    public bool HasRows => Rows.Count > 0;

    // [Claude - 2026.12.17] 최근 로그 읽기
    public void Reload()
    {
        m_oAll = m_oHub.Log.ReadRecent(500).Select(entry => new LogRow(entry)).ToList();
        Apply();
    }

    private void Apply()
    {
        var level = m_sLevel switch { "오류" => "ERROR", "경고" => "WARN", "정보" => "INFO", _ => string.Empty };
        var text = m_sSearch.Trim();
        Rows.Clear();
        foreach (var row in m_oAll)
        {
            if (level.Length > 0 && !string.Equals(row.Entry.Level, level, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length > 0
                && row.Message.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0
                && row.Operation.IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
            Rows.Add(row);
        }
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HasRows));
    }

    private async Task ExportAsync()
    {
        var path = m_oUi.SaveFile("진단 정보 내보내기", "ZIP 파일 (*.zip)|*.zip", string.Format("PC_Backup2_진단_{0:yyyyMMdd_HHmm}.zip", DateTime.Now));
        if (path is null) return;
        await Task.Run(() => m_oHub.Log.ExportDiagnostics(path));
        m_oUi.ShowToast("진단 정보를 저장했습니다. 문제를 알릴 때 함께 보내 주세요.", ToastKind.Success);
        m_oUi.OpenInExplorer(path);
    }
}
