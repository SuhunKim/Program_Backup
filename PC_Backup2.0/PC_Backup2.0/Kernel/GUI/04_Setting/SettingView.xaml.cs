using System.Windows;
using System.Windows.Controls;

namespace PC_Backup2;

public partial class SettingView : UserControl
{
    public SettingView()
    {
        InitializeComponent();
    }

    // [Claude - 2026.12.17] 탐색기에서 끌어온 폴더만 받아들인다.
    private void UiDragOver_FolderList(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void UiDrop_FolderList(object sender, DragEventArgs e)
    {
        if (DataContext is not SettingViewModel viewModel || e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (var path in paths.Where(Directory.Exists)) viewModel.AddFolderFromPath(path);
        e.Handled = true;
    }
}
