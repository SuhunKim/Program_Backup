using System.Windows;

namespace PC_Backup2;

/// <summary>UI 스레드가 아닌 곳(이벤트 콜백 등)에서 화면 상태를 바꿔야 할 때 UI 스레드로 넘겨 실행한다.</summary>
public static class UiThread
{
    // [Claude - 2026.12.17] UI 스레드 실행 도우미
    public static void Run(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
}
