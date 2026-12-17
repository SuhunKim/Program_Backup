using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace PC_Backup2;

/// <summary>화면 상태(ViewModel)의 공통 베이스. 값이 바뀌면 바인딩된 UI 에 알린다.</summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>동기 명령. CanExecute 는 WPF 의 CommandManager 가 필요할 때 다시 평가한다.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> m_oExecute;
    private readonly Func<object?, bool>? m_oCanExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        m_oExecute = execute;
        m_oCanExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => m_oCanExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => m_oExecute(parameter);
}

/// <summary>
/// 비동기 명령. 실행 중에는 같은 명령이 다시 실행되지 않으며, 처리되지 않은 예외는 ErrorHandler 로 보내
/// async void 처럼 앱을 죽이지 않고 사용자에게 알린다.
/// </summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> m_oExecute;
    private readonly Func<object?, bool>? m_oCanExecute;
    private bool m_bRunning;

    public static Action<Exception>? ErrorHandler { get; set; }

    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute is null ? null : _ => canExecute()) { }

    public AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        m_oExecute = execute;
        m_oCanExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => !m_bRunning && (m_oCanExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        m_bRunning = true;
        CommandManager.InvalidateRequerySuggested();
        try { await m_oExecute(parameter); }
        catch (Exception exception) { ErrorHandler?.Invoke(exception); }
        finally
        {
            m_bRunning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
