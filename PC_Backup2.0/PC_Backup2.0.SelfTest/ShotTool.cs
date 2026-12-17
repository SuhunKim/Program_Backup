using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PC_Backup2.Services;

namespace PC_Backup2.SelfTest;

/// <summary>
/// 화면을 PNG 로 저장하는 도구(`--shots 출력폴더`). 창을 화면 밖에 띄워 렌더링하므로 사용자 화면을 방해하지 않는다.
/// 임시 데이터 폴더와 샘플 백업을 만들어 쓰므로 실제 설정·백업은 건드리지 않는다.
/// </summary>
internal static class ShotTool
{
    public static int Run(string outDirectory, string[] filters)
    {
        var result = 0;
        var thread = new Thread(() =>
        {
            try { result = RunOnSta(outDirectory, filters); }
            catch (Exception exception) { Console.WriteLine(string.Format("예외: {0}", exception)); result = 2; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < end)
        {
            // 표준 DoEvents: 대기 중인 모든 작업(바인딩 갱신·await 연속 실행)을 처리한다.
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    /// <summary>샘플 프로그램 폴더와 여러 날짜의 백업을 만들고 설정을 저장한다.</summary>
    public static async Task<TestEnv> SeedAsync()
    {
        var env = new TestEnv();
        env.Settings.TargetProjectName = "A4_SIP#2";
        env.Settings.AppendProjectNameToFileName = false;
        new SettingsService().Save(env.Settings);

        // 여러 날짜의 오래된 백업(구버전 이름 형식, manifest 없음)
        var now = DateTime.Now;
        foreach (var (days, hour) in new[] { (1, 9), (1, 18), (2, 10), (4, 11), (6, 9), (9, 14), (9, 16), (12, 8), (20, 10) })
        {
            var at = now.Date.AddDays(-days).AddHours(hour).AddMinutes(30);
            var path = Path.Combine(env.Backup, string.Format("{0:yyyyMMdd} - {0:HHmm}.zip", at));
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry("_bin/App.exe").Open());
            writer.Write(new string('x', 2000 + days * 700));
        }

        // 실제 manifest 가 있는 백업 두 개(전체/선별)
        var catalog = new BackupCatalogService();
        var backup = new BackupService(catalog);
        await backup.CreateAsync(env.Settings, BackupKind.FullZip);
        env.Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">5</Item><Item name=\"b\">2</Item><Section><Value>x</Value></Section></Config>");
        env.Write("ConfigFile/note.txt", string.Join("\n", Enumerable.Range(1, 18).Select(i => i == 7 ? "line 7 (edited)" : string.Format("line {0}", i))));
        await backup.CreateAsync(env.Settings, BackupKind.SelectiveFolders, "nightly");
        // 현재 상태를 백업과 다르게 만든다(비교 화면 샘플).
        env.Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">9</Item><Item name=\"b\">2</Item><Section><Value>y</Value></Section></Config>");
        env.Write("ConfigFile/note.txt", string.Join("\n", Enumerable.Range(1, 22).Select(i => i == 12 ? "line 12 changed" : string.Format("line {0}", i))));
        File.Delete(env.P("_bin/lib.dll"));
        env.Write("ConfigFile/new.txt", "new file");
        return env;
    }

    private static int RunOnSta(string outDirectory, string[] filters)
    {
        Directory.CreateDirectory(outDirectory);
        // 설정·로그가 실제 사용자 데이터 폴더(%LOCALAPPDATA%)에 섞이지 않도록 임시 폴더로 격리한다.
        var isolatedData = Path.Combine(Path.GetTempPath(), string.Format("pcb2shots-data-{0}", Guid.NewGuid().ToString("N")));
        AppPaths.DataRootOverride = isolatedData;
        using var env = SeedAsync().GetAwaiter().GetResult();

        // 실제 앱의 UI 스레드처럼 await 이후가 UI 스레드로 돌아오게 한다(없으면 연속 실행이 풀 스레드에서 일어난다).
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        // XAML 바인딩 오류(읽기 전용 속성에 TwoWay 등)를 콘솔에 드러낸다.
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorListener());
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = System.Diagnostics.SourceLevels.Warning;

        // App 을 만들면 WPF 가 첫 이벤트 처리 때 실제 OnStartup(진짜 메인 창 표시)을 실행하므로, 순수 Application 에 리소스만 합친다.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/PC_Backup2.0;component/_util/Theme/Theme.Light.xaml", UriKind.Absolute) });
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/PC_Backup2.0;component/_util/Theme/Styles.xaml", UriKind.Absolute) });

        var failures = 0;
        foreach (var theme in new[] { ThemeManager.Light, ThemeManager.Dark })
        {
            ThemeManager.Apply(theme);
            var hub = new ServiceHub();
            hub.Current.Theme = theme;
            var viewModel = new MainViewModel(hub);
            // 창을 실제로 띄우지 않는다: 화면 잠금·원격 세션처럼 창 합성이 막히는 환경에서도 멈추지 않고, 사용자 화면도 방해하지 않는다.
            var window = new MainWindow(viewModel) { Width = 1320, Height = 860 };
            var root = (FrameworkElement)window.Content;
            Layout(root);

            foreach (var scenario in Scenarios.All)
            {
                if (filters.Length > 0 && !filters.Any(filter => scenario.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    var page = scenario.Page;
                    Console.WriteLine(string.Format("이동: {0}/{1}", theme, scenario.Name));
                    var navigation = viewModel.NavigateAsync(page);
                    Console.WriteLine("이동 호출 반환");
                    Pump(900);
                    Console.WriteLine(string.Format("이동 상태: {0} {1}", navigation.Status, navigation.Exception?.GetBaseException().Message));
                    scenario.Setup?.Invoke(viewModel, Pump);
                    Pump(700);
                    Console.WriteLine("레이아웃 계산");
                    Layout(root);
                    var file = Path.Combine(outDirectory, string.Format("{0}-{1}.png", theme.ToLowerInvariant(), scenario.Name));
                    Save(window, file);
                    Console.WriteLine(string.Format("저장: {0}", file));
                }
                catch (Exception exception)
                {
                    failures++;
                    Console.WriteLine(string.Format("실패({0}/{1}): {2}", theme, scenario.Name, exception));
                }
            }
        }
        try { Directory.Delete(isolatedData, true); } catch { /* 임시 폴더 정리 실패는 무시한다. */ }
        return failures == 0 ? 0 : 1;
    }

    private static void Layout(FrameworkElement root)
    {
        var size = new Size(1320, 860);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
    }

    private static void Save(Window window, string path)
    {
        var width = 1320;
        var height = 860;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        // Window.Content 만 그리면 창 배경이 빠지므로 배경을 먼저 칠한다.
        var background = new DrawingVisual();
        using (var context = background.RenderOpen())
            context.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render((Visual)window.Content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}

internal sealed record Scenario(string Name, PageId Page, Action<MainViewModel, Action<int>>? Setup = null);

internal static class Scenarios
{
    public static readonly IReadOnlyList<Scenario> All = new List<Scenario>
    {
        new("1-dashboard", PageId.Dashboard),
        new("2-backup", PageId.Backup),
        new("2-backup-done", PageId.Backup, (vm, pump) =>
        {
            // 실제로 전체 백업을 실행해 진행 막대·결과 배너 바인딩까지 거친다.
            var page = (BackupViewModel)vm.GetPage(PageId.Backup);
            page.StartCommand.Execute(null);
            pump(3500);
            Console.WriteLine(string.Format("[상태] IsRunning={0} HasResult={1} Title={2} Estimate={3} Percent={4}", page.IsRunning, page.HasResult, page.ResultTitle, page.EstimateText, page.Progress.Percent));
        }),
        new("3-recovery", PageId.Recovery),
        new("3-recovery-compare", PageId.Recovery, (vm, pump) =>
        {
            var page = (RecoveryViewModel)vm.GetPage(PageId.Recovery);
            page.CompareCommand.Execute(null);
            pump(2500);
            Console.WriteLine(string.Format("[상태] 차이 {0}건 / 요약 {1}", page.Differences.Count, page.CompareSummary));
            if (page.Differences.Count > 0) { page.SelectedDiff = page.Differences.FirstOrDefault(item => item.RelativePath.EndsWith("note.txt")) ?? page.Differences[0]; pump(1200); }
        }),
        new("4-history-xml", PageId.History, (vm, pump) =>
        {
            var page = (HistoryViewModel)vm.GetPage(PageId.History);
            page.Xml.DestinationRecord = page.Xml.Records.FirstOrDefault(item => item.Manifest is not null && item.Kind == BackupKind.FullZip) ?? page.Xml.DestinationRecord;
            page.Xml.CompareCommand.Execute(null);
            pump(2500);
            Console.WriteLine(string.Format("[상태] 값그룹 {0} 파일그룹 {1} / {2}", page.Xml.ValueGroups.Count, page.Xml.FileGroups.Count, page.Xml.Summary));
        }),
        new("4-history-log", PageId.History, (vm, pump) =>
        {
            var page = (HistoryViewModel)vm.GetPage(PageId.History);
            page.Tab = HistoryTab.Log;
            pump(800);
        }),
        new("4-history-backups", PageId.History, (vm, pump) =>
        {
            var page = (HistoryViewModel)vm.GetPage(PageId.History);
            page.Tab = HistoryTab.Backups;
            pump(800);
            page.Tab = HistoryTab.Xml;
            page.Tab = HistoryTab.Backups;
            pump(500);
        }),
        new("5-setting", PageId.Setting),
        new("5-setting-edit", PageId.Setting, (vm, pump) =>
        {
            // 값을 일부러 잘못 고쳐 저장 바(변경 표시 + 오류 목록)를 확인한다.
            var page = (SettingViewModel)vm.GetPage(PageId.Setting);
            page.RetentionEnabled = true;
            page.RetentionLatestText = "0";
            page.ScheduleEnabled = true;
            page.ScheduleTimeText = "25:99";
            pump(600);
            Console.WriteLine(string.Format("[상태] dirty={0} 오류={1}", page.IsDirty, string.Join(" | ", page.Errors)));
        })
    };
}

internal sealed class BindingErrorListener : System.Diagnostics.TraceListener
{
    public override void Write(string? message) { }
    public override void WriteLine(string? message) => Console.WriteLine(string.Format("[바인딩] {0}", message));
}
