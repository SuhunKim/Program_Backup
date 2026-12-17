using System.ComponentModel;
using System.Windows;
using PC_Backup2.Services;

namespace PC_Backup2;

public partial class MainWindow : Window
{
    private readonly MainViewModel m_oViewModel;

    public MainWindow(MainViewModel viewModel)
    {
        m_oViewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);
        Loaded += async (_, _) => await m_oViewModel.NavigateAsync(PageId.Dashboard);
        Closing += OnWindowClosing;
    }

    /// <summary>백업·복원이 진행 중일 때 창을 닫으면 작업이 중간에 끊기므로 한 번 더 확인한다.</summary>
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!m_oViewModel.Hub.IsBusy) return;
        var answer = MessageBox.Show(this, "작업이 진행 중입니다. 지금 종료하면 작업이 중단됩니다.\n그래도 종료할까요?",
            "종료 확인", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) e.Cancel = true;
    }
}
