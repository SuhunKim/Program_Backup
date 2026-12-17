using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using PC_Backup2.Services;

namespace PC_Backup2;

/// <summary>대화상자 한 개의 내용. 확인/취소 결과는 Completion 으로 호출자에게 돌아간다.</summary>
public sealed class DialogViewModel
{
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string ConfirmText { get; init; } = "확인";
    public string CancelText { get; init; } = "취소";
    public bool ShowCancel { get; init; } = true;
    public bool IsDanger { get; init; }
    public ToastKind Kind { get; init; } = ToastKind.Info;
    public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string Glyph => Kind switch
    {
        ToastKind.Success => "",
        ToastKind.Warning => "",
        ToastKind.Error => "",
        _ => ""
    };
}

public sealed class ToastItem
{
    public string Message { get; init; } = string.Empty;
    public ToastKind Kind { get; init; }

    public string Glyph => Kind switch
    {
        ToastKind.Success => "",
        ToastKind.Warning => "",
        ToastKind.Error => "",
        _ => ""
    };
}

/// <summary>
/// 메인 창의 상태: 사이드바 이동, 현재 화면, 토스트·대화상자, 테마, 작업 중 표시.
/// 페이지 ViewModel 은 이 객체를 IUiServices 로만 알고 창을 직접 만지지 않는다.
/// </summary>
public sealed class MainViewModel : ViewModelBase, IUiServices
{
    private readonly Dictionary<PageId, PageViewModel> m_oPages = new();
    private PageViewModel m_oCurrentPage;
    private PageId m_eCurrentPageId = PageId.Dashboard;
    private DialogViewModel? m_oDialog;
    private bool m_bIsBusy;
    private string m_sBusyText = string.Empty;
    private string m_sProjectName = string.Empty;
    private bool m_bIsDark;

    public ServiceHub Hub { get; }
    public ObservableCollection<ToastItem> Toasts { get; } = new();
    public ICommand ToggleThemeCommand { get; }
    public ICommand ConfirmDialogCommand { get; }
    public ICommand CancelDialogCommand { get; }
    public string VersionText { get; } = string.Format("v{0}", typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "2.0.0");

    public MainViewModel(ServiceHub hub)
    {
        Hub = hub;
        m_oPages[PageId.Dashboard] = new DashboardViewModel(hub, this);
        m_oPages[PageId.Backup] = new BackupViewModel(hub, this);
        m_oPages[PageId.Recovery] = new RecoveryViewModel(hub, this);
        m_oPages[PageId.History] = new HistoryViewModel(hub, this);
        m_oPages[PageId.Setting] = new SettingViewModel(hub, this);
        m_oCurrentPage = m_oPages[PageId.Dashboard];

        m_bIsDark = string.Equals(hub.Current.Theme, ThemeManager.Dark, StringComparison.OrdinalIgnoreCase);
        m_sProjectName = ProjectNameText();
        ToggleThemeCommand = new RelayCommand(() => SetTheme(IsDark ? ThemeManager.Light : ThemeManager.Dark));
        ConfirmDialogCommand = new RelayCommand(() => CloseDialog(true));
        CancelDialogCommand = new RelayCommand(() => CloseDialog(false));

        hub.BusyChanged += (_, _) => OnUi(RefreshBusy);
        hub.SettingsChanged += (_, _) => OnUi(() => ProjectName = ProjectNameText());
        AsyncRelayCommand.ErrorHandler = exception => OnUi(() => HandleUnexpected(exception));
    }

    public PageViewModel CurrentPage
    {
        get => m_oCurrentPage;
        private set => SetProperty(ref m_oCurrentPage, value);
    }

    /// <summary>사이드바 선택. 값을 바꾸면 해당 화면으로 이동한다.</summary>
    public PageId CurrentPageId
    {
        get => m_eCurrentPageId;
        set { if (value != m_eCurrentPageId) _ = NavigateAsync(value); }
    }

    public DialogViewModel? Dialog
    {
        get => m_oDialog;
        private set { if (SetProperty(ref m_oDialog, value)) OnPropertyChanged(nameof(HasDialog)); }
    }

    public bool HasDialog => m_oDialog is not null;

    public bool IsBusy
    {
        get => m_bIsBusy;
        private set => SetProperty(ref m_bIsBusy, value);
    }

    public string BusyText
    {
        get => m_sBusyText;
        private set => SetProperty(ref m_sBusyText, value);
    }

    public string ProjectName
    {
        get => m_sProjectName;
        private set => SetProperty(ref m_sProjectName, value);
    }

    public bool IsDark
    {
        get => m_bIsDark;
        private set => SetProperty(ref m_bIsDark, value);
    }

    public PageViewModel GetPage(PageId id) => m_oPages[id];

    private string ProjectNameText() =>
        string.IsNullOrWhiteSpace(Hub.Current.TargetProjectName) ? "프로젝트 미설정" : Hub.Current.TargetProjectName;

    private void RefreshBusy()
    {
        IsBusy = Hub.IsBusy;
        BusyText = Hub.IsBusy ? string.Format("{0} 진행 중", Hub.BusyName) : string.Empty;
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void HandleUnexpected(Exception exception)
    {
        Hub.Log.LogError("처리되지 않은 예외", exception);
        ShowToast(string.Format("예상하지 못한 오류가 발생했습니다: {0}", exception.Message), ToastKind.Error);
    }

    // ───────── IUiServices ─────────

    public async Task NavigateAsync(PageId page, object? parameter = null)
    {
        m_eCurrentPageId = page;
        OnPropertyChanged(nameof(CurrentPageId));
        CurrentPage = m_oPages[page];
        await CurrentPage.OnShownAsync(parameter);
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool danger = false)
    {
        var dialog = new DialogViewModel
        {
            Title = title, Message = message, ConfirmText = confirmText, CancelText = cancelText, IsDanger = danger,
            Kind = danger ? ToastKind.Warning : ToastKind.Info
        };
        return await ShowDialogAsync(dialog);
    }

    public async Task AlertAsync(string title, string message, ToastKind kind = ToastKind.Info) =>
        await ShowDialogAsync(new DialogViewModel { Title = title, Message = message, ShowCancel = false, Kind = kind, ConfirmText = "확인" });

    private async Task<bool> ShowDialogAsync(DialogViewModel dialog)
    {
        while (Dialog is not null) await Dialog.Completion.Task;
        Dialog = dialog;
        return await dialog.Completion.Task;
    }

    private void CloseDialog(bool result)
    {
        var dialog = Dialog;
        Dialog = null;
        dialog?.Completion.TrySetResult(result);
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Info)
    {
        OnUi(() =>
        {
            var toast = new ToastItem { Message = message, Kind = kind };
            Toasts.Add(toast);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == ToastKind.Error ? 8 : 4.5) };
            timer.Tick += (_, _) => { timer.Stop(); Toasts.Remove(toast); };
            timer.Start();
        });
    }

    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FolderName : null;
    }

    public string? PickFile(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultName, OverwritePrompt = true };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }

    public void OpenInExplorer(string path)
    {
        try
        {
            if (File.Exists(path)) Process.Start("explorer.exe", string.Format("/select,\"{0}\"", path))?.Dispose();
            else if (Directory.Exists(path)) Process.Start("explorer.exe", string.Format("\"{0}\"", path))?.Dispose();
            else ShowToast("열 수 있는 경로가 없습니다.", ToastKind.Warning);
        }
        catch (Exception exception)
        {
            ShowToast(string.Format("탐색기를 열지 못했습니다: {0}", exception.Message), ToastKind.Error);
        }
    }

    public void SetTheme(string theme)
    {
        ThemeManager.Apply(theme);
        IsDark = ThemeManager.Current == ThemeManager.Dark;
        if (!string.Equals(Hub.Current.Theme, ThemeManager.Current, StringComparison.Ordinal))
        {
            try { Hub.UpdateSettings(settings => settings.Theme = ThemeManager.Current); }
            catch (Exception exception) { Hub.Log.LogError("테마 설정을 저장하지 못했습니다.", exception); }
        }
    }
}
