using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PC_Backup2;

/// <summary>라이트/다크 테마 사전을 교체하고, 다크일 때 창 제목 표시줄도 어둡게 맞춘다.</summary>
public static class ThemeManager
{
    public const string Light = "Light";
    public const string Dark = "Dark";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static string Current { get; private set; } = Light;

    public static void Apply(string? theme)
    {
        var name = string.Equals(theme, Dark, StringComparison.OrdinalIgnoreCase) ? Dark : Light;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var source = new Uri(string.Format("pack://application:,,,/PC_Backup2.0;component/_util/Theme/Theme.{0}.xaml", name), UriKind.Absolute);
        dictionaries[0] = new ResourceDictionary { Source = source };
        Current = name;
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
    }

    /// <summary>Windows 10 1809+ / 11 에서 제목 표시줄을 다크 모드로 바꾼다. 지원하지 않는 환경이면 조용히 무시한다.</summary>
    public static void ApplyTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            var dark = Current == Dark ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }
        catch { /* 제목 표시줄 색은 장식이므로 실패해도 무시한다. */ }
    }
}
