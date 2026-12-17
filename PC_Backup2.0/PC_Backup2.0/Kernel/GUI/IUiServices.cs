namespace PC_Backup2;

public enum PageId
{
    Dashboard,
    Backup,
    Recovery,
    History,
    Setting
}

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>페이지 ViewModel 이 창과 대화하는 통로: 대화상자, 토스트, 화면 이동, 파일/폴더 선택.</summary>
public interface IUiServices
{
    Task<bool> ConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool danger = false);
    Task AlertAsync(string title, string message, ToastKind kind = ToastKind.Info);
    void ShowToast(string message, ToastKind kind = ToastKind.Info);
    Task NavigateAsync(PageId page, object? parameter = null);
    string? PickFolder(string title, string? initialDirectory = null);
    string? PickFile(string title, string filter, string? initialDirectory = null);
    string? SaveFile(string title, string filter, string defaultName);
    void OpenInExplorer(string path);
    void SetTheme(string theme);
}

/// <summary>사이드바에서 선택되는 화면 하나의 공통 베이스.</summary>
public abstract class PageViewModel : ViewModelBase
{
    protected PageViewModel(Services.ServiceHub hub, IUiServices ui)
    {
        Hub = hub;
        Ui = ui;
    }

    public Services.ServiceHub Hub { get; }
    public IUiServices Ui { get; }

    public abstract string Title { get; }
    public abstract string Subtitle { get; }

    /// <summary>사이드바로 이 화면이 열릴 때마다 호출된다. parameter 는 다른 화면이 넘긴 값(예: 선택할 백업).</summary>
    public virtual Task OnShownAsync(object? parameter) => Task.CompletedTask;
}
