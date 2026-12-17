using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using PC_Backup2.Services;

namespace PC_Backup2;

public partial class App : Application
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    private const int AttachParentProcess = -1;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 명령줄 모드(작업 스케줄러·BAT): 창 없이 실행하고 종료 코드로 결과를 알린다.
        if (CliRunner.IsCliInvocation(e.Args))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            AttachConsole(AttachParentProcess);
            int code;
            try { code = Task.Run(() => CliRunner.RunAsync(e.Args, Console.Out)).GetAwaiter().GetResult(); }
            catch (Exception exception)
            {
                new LogManager().LogError("CLI 실행 중 예외", exception, "CLI");
                Console.Error.WriteLine(exception.Message);
                code = CliRunner.ExitFailure;
            }
            Console.Out.Flush();
            Environment.Exit(code);
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var hub = new ServiceHub();
        ThemeManager.Apply(hub.Current.Theme);

        // 이전 실행이 복원 도중 끊겼다면 원본을 먼저 되돌린다.
        string? recoveryNotice = null;
        try
        {
            var recovered = RestoreTransaction.RecoverPending();
            if (recovered > 0)
            {
                hub.Log.LogWarning(string.Format("중단된 복원 {0}건을 원상 복구했습니다.", recovered), "Restore");
                recoveryNotice = string.Format("이전에 중단된 복원 {0}건을 원래 상태로 되돌렸습니다.", recovered);
            }
        }
        catch (Exception exception)
        {
            hub.Log.LogError("중단된 복원 복구에 실패했습니다.", exception, "Restore");
            recoveryNotice = string.Format("중단된 복원을 복구하지 못했습니다. 로그를 확인하세요: {0}", exception.Message);
        }

        var viewModel = new MainViewModel(hub);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();
        if (recoveryNotice is not null) viewModel.ShowToast(recoveryNotice, ToastKind.Warning);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        new LogManager().LogError("처리되지 않은 UI 예외", e.Exception, "UI");
        MessageBox.Show(string.Format("예상하지 못한 오류가 발생했습니다.\n{0}\n\n자세한 내용은 작업 로그를 확인하세요.", e.Exception.Message),
            "오류", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
