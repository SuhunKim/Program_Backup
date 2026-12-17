using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using PC_Backup2.Services;

namespace PC_Backup2.SelfTest;

/// <summary>동기 호출되는 IProgress. Progress&lt;T&gt; 는 스레드 풀에 비동기로 게시돼 취소 타이밍 검증에 쓸 수 없다.</summary>
internal sealed class SyncProgress<T> : IProgress<T>
{
    private readonly Action<T> m_oAction;
    public SyncProgress(Action<T> action) { m_oAction = action; }
    public void Report(T value) => m_oAction(value);
}

/// <summary>테스트 하나가 쓰는 임시 원본 트리·백업 폴더·설정.</summary>
internal sealed class TestEnv : IDisposable
{
    public string Root { get; }
    public string Prog => Path.Combine(Root, "prog");
    public string Backup => Path.Combine(Root, "backup");
    public AppSettings Settings { get; }

    public TestEnv()
    {
        Root = Path.Combine(Path.GetTempPath(), string.Format("pcb2test-{0}", Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Backup);
        Write("_bin/App.exe", "MZ-fake-exe-content");
        Write("_bin/lib.dll", "library-bytes-1234567890");
        Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">1</Item><Item name=\"b\">2</Item><Section><Value>x</Value></Section></Config>");
        Write("ConfigFile/sub/other.xml", "<Other><Flag>true</Flag></Other>");
        Write("ConfigFile/note.txt", string.Join("\n", Enumerable.Range(1, 20).Select(i => string.Format("line {0}", i))));
        Write("Other/readme.txt", "not in selective scope");
        Settings = new AppSettings
        {
            TargetProjectName = "TestProj",
            ExecutablePath = Path.Combine(Prog, "_bin", "App.exe"),
            BackupRootPath = Backup,
            SelectiveFolderNames = new List<string> { "_bin", "ConfigFile" }
        };
    }

    public string P(string relative) => Path.Combine(Prog, relative.Replace('/', Path.DirectorySeparatorChar));

    public void Write(string relative, string content)
    {
        var path = P(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    public Dictionary<string, string> Tree() => Directory.EnumerateFiles(Prog, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(Prog, file).Replace('\\', '/'),
            file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))), StringComparer.OrdinalIgnoreCase);

    public int BackupEntryCount => Directory.GetFileSystemEntries(Backup).Length;

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { }
    }
}

internal static partial class Program
{
    private static int m_iPassed;
    private static readonly List<string> m_oFailures = new();

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--shots")
            return ShotTool.Run(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "pcb2shots"), args.Skip(2).ToArray());

        var dataRoot = Path.Combine(Path.GetTempPath(), string.Format("pcb2data-{0}", Guid.NewGuid().ToString("N")));
        AppPaths.DataRootOverride = dataRoot;
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine(string.Format("PC_Backup2.0 내부 테스트 (데이터 폴더: {0})", dataRoot));

        await Run("01 백업 이름 해석(신규/레거시/폴더/작성중)", TestParseNames);
        await Run("02 전체 백업: 생성·manifest·진행률·검증·잔여물 없음", TestFullBackup);
        await Run("03 선별 백업: 선별 폴더만 포함", TestSelectiveBackup);
        await Run("04 접미사 정리와 같은 분 충돌 순번", TestSuffixAndCollision);
        await Run("05 취소: 사전 취소/진행 중 취소 시 잔여물 없음", TestCancel);
        await Run("06 잠긴 파일: 사전 검사 실패와 잔여물 없음", TestLockedFile);
        await Run("07 변조 탐지: 검증 실패, 복원 차단, 원본 불변", TestTamper);
        await Run("08 전체 복원: 원본 복구, 추가 파일 보존", TestRestoreFull);
        await Run("09 선택 파일 복원: 지정한 파일만", TestRestoreSelected);
        await Run("10 출처 불일치 복원 차단", TestOriginMismatch);
        await Run("11 복원 취소 롤백: 적용 중 취소 시 원상 복구", TestRestoreCancelRollback);
        await Run("12 중단된 복원 저널 복구(RecoverPending)", TestJournalRecovery);
        await Run("13 파일 비교: 변경/백업에만/현재에만, 공백 변경, 선별 범위", TestCompare);
        await Run("14 줄 단위 diff 미리보기", TestPreview);
        await Run("15 XML 비교·적용: 값 차이, 존재 차이, 변경 후 적용 차단", TestXml);
        await Run("16 보존 정책 계획·삭제 안전장치", TestRetentionPlan);
        await Run("17 백업 직후 보존 정책 자동 적용", TestRetentionOnBackup);
        await Run("18 설정: 저장/불러오기, 스냅샷, 검증, 기존 XML 가져오기", TestSettings);
        await Run("19 예약 백업 인자 생성(작업 스케줄러 미실행)", TestSchedulerArguments);
        await Run("20 CLI: --backup / --verify-latest / --retention / 사용법 오류", TestCli);
        await Run("21 작업 조율: 같은 경로 동시 작업 차단", TestCoordinator);
        await Run("22 ZIP 안전 해제: 경로 이탈 거부", TestZipTraversal);
        await Run("23 구버전 폴더 백업(manifest 없음) 목록·복원", TestLegacyFolder);
        await Run("24 연결 경로(junction) 포함 시 백업 거부", TestJunction);
        await Run("25 TextDiff/LineDiff 기본 동작", TestDiffUtilities);
        await Run("26 ServiceHub: 설정 저장 알림, 작업 중 표시, 소스 루트 보존", TestServiceHub);
        await Run("27 로그 기록/조회/진단 ZIP", TestLog);
        await Run("28 백업 삭제 후 카탈로그 갱신과 날짜별 그룹", TestCatalogGrouping);
        await Run("29 화면 VM: 대시보드 집계·점검 항목", TestDashboardViewModel);
        await Run("30 화면 VM: 백업 시작·결과·설정 오류 차단", TestBackupViewModel);
        await Run("31 화면 VM: 복원(비교·선택 복원·취소·안전 백업·전체 복원)", TestRecoveryViewModel);
        await Run("32 화면 VM: 설정 검증·저장·되돌리기·선별 폴더", TestSettingViewModel);
        await Run("33 화면 VM: 이력(XML 비교/적용, 백업 관리, 로그 필터)", TestHistoryViewModel);
        await Run("34 화면 VM: 메인(이동·대화상자·토스트·작업 중 표시)", TestMainViewModel);

        Console.WriteLine();
        Console.WriteLine(string.Format("통과 {0} / 실패 {1}", m_iPassed, m_oFailures.Count));
        foreach (var failure in m_oFailures) Console.WriteLine(string.Format("  ✗ {0}", failure));
        try { Directory.Delete(dataRoot, true); } catch { }
        return m_oFailures.Count == 0 ? 0 : 1;
    }

    private static async Task Run(string name, Func<Task> test)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            await test();
            m_iPassed++;
            Console.WriteLine(string.Format("  ✓ {0}  ({1} ms)", name, watch.ElapsedMilliseconds));
        }
        catch (Exception exception)
        {
            m_oFailures.Add(string.Format("{0} — {1}", name, exception.Message));
            Console.WriteLine(string.Format("  ✗ {0}\n      {1}", name, exception.ToString().Replace("\n", "\n      ")));
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertSameTree(Dictionary<string, string> expected, Dictionary<string, string> actual, string label)
    {
        var missing = expected.Keys.Except(actual.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var extra = actual.Keys.Except(expected.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var changed = expected.Keys.Intersect(actual.Keys, StringComparer.OrdinalIgnoreCase).Where(key => expected[key] != actual[key]).ToList();
        Assert(missing.Count == 0 && extra.Count == 0 && changed.Count == 0,
            string.Format("{0}: 없음[{1}] 추가[{2}] 다름[{3}]", label, string.Join(",", missing), string.Join(",", extra), string.Join(",", changed)));
    }

    private static async Task<BackupRecord> MakeBackup(TestEnv env, BackupKind kind = BackupKind.FullZip, string suffix = "", AppSettings? settings = null)
    {
        var backup = new BackupService(new BackupCatalogService());
        var (result, record) = await backup.CreateAsync(settings ?? env.Settings, kind, suffix);
        Assert(result.Succeeded && record is not null, string.Format("백업 생성 실패: {0}", result.Message));
        return record!;
    }

    private static BackupRecord Reload(TestEnv env, BackupRecord record)
    {
        var catalog = new BackupCatalogService();
        return catalog.Refresh(env.Backup).Values.SelectMany(list => list).Single(item => item.FullPath == record.FullPath);
    }

    // ───────────────────────── 테스트 ─────────────────────────

    private static Task TestParseNames()
    {
        void Expect(string name, bool ok, BackupKind kind = BackupKind.FullZip, string time = "")
        {
            var parsed = BackupCatalogService.TryParseBackupFileName(name, out var createdAt, out var parsedKind);
            Assert(parsed == ok, string.Format("{0}: 해석 결과 {1}", name, parsed));
            if (!ok) return;
            Assert(parsedKind == kind, string.Format("{0}: 종류 {1}", name, parsedKind));
            if (time.Length > 0) Assert(createdAt.ToString("yyyy-MM-dd HH:mm:ss") == time, string.Format("{0}: 시각 {1}", name, createdAt));
        }
        Expect("20261217 - 1030.zip", true, BackupKind.FullZip, "2026-12-17 10:30:00");
        Expect("20261217 - 1030 - proj - 01.zip", true, BackupKind.FullZip, "2026-12-17 10:30:00");
        Expect("20261217-1030_files.zip", true, BackupKind.SelectiveFolders);
        Expect("20261217 - 1030_files", true, BackupKind.SelectiveFolders);
        Expect("MyProg_20261217103045.zip", true, BackupKind.FullZip, "2026-12-17 10:30:45");
        Expect("MyProg_20261217103045_files", true, BackupKind.SelectiveFolders);
        Expect(".pcbackup-pending-abc123", false);
        Expect("random.zip", false);
        Expect("20261317 - 1030.zip", false);
        return Task.CompletedTask;
    }

    private static async Task TestFullBackup()
    {
        using var env = new TestEnv();
        var percents = new List<int>();
        var backup = new BackupService(new BackupCatalogService());
        var (result, record) = await backup.CreateAsync(env.Settings, BackupKind.FullZip, "", new SyncProgress<OperationProgress>(item => percents.Add(item.Percent)));
        Assert(result.Succeeded && record is not null, result.Message);
        Assert(File.Exists(record!.FullPath), "ZIP 파일이 없음");
        Assert(record.FileName.EndsWith(".zip") && !record.FileName.Contains("_files"), record.FileName);
        Assert(BackupCatalogService.TryParseBackupFileName(record.FileName, out _, out var kind) && kind == BackupKind.FullZip, "이름 해석 실패");
        Assert(record.Manifest!.Files.Count == 6, string.Format("manifest 파일 수 {0}", record.Manifest.Files.Count));
        Assert(percents.Count > 0 && percents[^1] == 100, "진행률이 100으로 끝나지 않음");
        Assert(percents.Zip(percents.Skip(1), (a, b) => b >= a).All(ok => ok), "진행률이 역행함");
        Assert(!Directory.GetFileSystemEntries(env.Backup).Any(path => Path.GetFileName(path).StartsWith(".pcbackup-pending")), "미완성 파일이 남음");

        var verified = await backup.VerifyAsync(Reload(env, record));
        Assert(verified.Status == OperationStatus.Success, verified.Message);
        var reloaded = Reload(env, record);
        Assert(reloaded.Manifest is not null && reloaded.MetadataError.Length == 0, "카탈로그에서 manifest 를 읽지 못함");
        using var archive = ZipFile.OpenRead(record.FullPath);
        Assert(archive.Entries.Any(entry => entry.FullName == BackupManifestService.FileName), "ZIP 안에 manifest 가 없음");
        Assert(archive.Entries.Any(entry => entry.FullName == "ConfigFile/sub/other.xml"), "상대 경로 구분자가 '/' 가 아님");
    }

    private static async Task TestSelectiveBackup()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env, BackupKind.SelectiveFolders);
        Assert(record.FileName.EndsWith("_files.zip"), record.FileName);
        var paths = record.Manifest!.Files.Select(file => file.Path).ToList();
        Assert(paths.Count == 5, string.Format("파일 수 {0}", paths.Count));
        Assert(!paths.Any(path => path.StartsWith("Other/")), "선별 범위 밖 파일이 포함됨");
        Assert(record.Kind == BackupKind.SelectiveFolders && record.Manifest.SelectedFolders.Count == 2, "manifest 범위 기록 오류");
    }

    private static async Task TestSuffixAndCollision()
    {
        using var env = new TestEnv();
        var first = await MakeBackup(env, BackupKind.FullZip, "a/b:c");
        var second = await MakeBackup(env, BackupKind.FullZip, "a/b:c");
        Assert(first.FileName.Contains("abc"), string.Format("접미사 정리 실패: {0}", first.FileName));
        Assert(first.FileName != second.FileName, "이름 충돌");
        var records = new BackupCatalogService().Refresh(env.Backup).Values.SelectMany(list => list).ToList();
        Assert(records.Count == 2, string.Format("목록 {0}개", records.Count));
        Assert(second.FileName.Contains(" - 01") || second.CreatedAt.Minute != first.CreatedAt.Minute, string.Format("순번 없음: {0}", second.FileName));
        Assert(BackupService.PreviewFileName("my proj", BackupKind.SelectiveFolders).EndsWith("my proj_files.zip"), "미리보기 이름 오류");
    }

    private static async Task TestCancel()
    {
        using var env = new TestEnv();
        var backup = new BackupService(new BackupCatalogService());

        using (var source = new CancellationTokenSource())
        {
            source.Cancel();
            var (result, _) = await backup.CreateAsync(env.Settings, BackupKind.FullZip, "", null, source.Token);
            Assert(result.Status == OperationStatus.Canceled, string.Format("사전 취소 상태 {0}: {1}", result.Status, result.Message));
            Assert(env.BackupEntryCount == 0, "사전 취소 후 파일이 남음");
        }

        // 압축 도중 취소 (큰 파일을 추가해 여러 버퍼가 오가게 한다).
        File.WriteAllBytes(env.P("ConfigFile/big.bin"), new byte[6 * 1024 * 1024]);
        using (var source = new CancellationTokenSource())
        {
            var progress = new SyncProgress<OperationProgress>(item => { if (item.Stage.Contains("압축") && item.BytesDone > 0) source.Cancel(); });
            var (result, _) = await backup.CreateAsync(env.Settings, BackupKind.FullZip, "", progress, source.Token);
            Assert(result.Status == OperationStatus.Canceled, string.Format("진행 중 취소 상태 {0}: {1}", result.Status, result.Message));
            Assert(env.BackupEntryCount == 0, "진행 중 취소 후 미완성 파일이 남음");
        }
    }

    private static async Task TestLockedFile()
    {
        using var env = new TestEnv();
        var backup = new BackupService(new BackupCatalogService());
        using var held = new FileStream(env.P("_bin/lib.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var (result, record) = await backup.CreateAsync(env.Settings, BackupKind.FullZip);
        Assert(result.Status == OperationStatus.Failed && record is null, "잠긴 파일인데 실패하지 않음");
        Assert(result.Message.Contains("lib.dll"), string.Format("잠긴 파일명이 메시지에 없음: {0}", result.Message));
        Assert(env.BackupEntryCount == 0, "실패 후 파일이 남음");

        var relaxed = env.Settings.Snapshot();
        relaxed.CheckFileLocksBeforeBackup = false;
        var (result2, _) = await backup.CreateAsync(relaxed, BackupKind.FullZip);
        Assert(result2.Status == OperationStatus.Failed, "사전 검사를 꺼도 읽기 실패는 실패로 보고해야 함");
        Assert(env.BackupEntryCount == 0, "사전 검사 OFF 실패 후 파일이 남음");
    }

    private static void TamperZip(string zipPath, string entryName, string newContent)
    {
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
        archive.GetEntry(entryName)!.Delete();
        using var writer = new StreamWriter(archive.CreateEntry(entryName).Open(), new UTF8Encoding(false));
        writer.Write(newContent);
    }

    private static async Task TestTamper()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env);
        TamperZip(record.FullPath, "ConfigFile/note.txt", "tampered");
        var reloaded = Reload(env, record);

        var backup = new BackupService(new BackupCatalogService());
        var verified = await backup.VerifyAsync(reloaded);
        Assert(verified.Status == OperationStatus.Failed, string.Format("변조를 못 찾음: {0}", verified.Message));

        env.Write("ConfigFile/settings.xml", "<Config>changed</Config>");
        var before = env.Tree();
        var restored = await new RecoveryService().RestoreAsync(reloaded, env.Settings);
        Assert(restored.Status == OperationStatus.Failed && restored.Message.Contains("검증 실패"), string.Format("복원이 차단되지 않음: {0}", restored.Message));
        AssertSameTree(before, env.Tree(), "변조 백업 복원 시도 후 원본");
    }

    private static async Task TestRestoreFull()
    {
        using var env = new TestEnv();
        var original = env.Tree();
        var record = await MakeBackup(env);

        env.Write("ConfigFile/settings.xml", "<Config>broken</Config>");
        File.Delete(env.P("_bin/lib.dll"));
        env.Write("ConfigFile/extra.txt", "added after backup");
        env.Write("Other/readme.txt", "changed");

        var result = await new RecoveryService().RestoreAsync(Reload(env, record), env.Settings);
        Assert(result.Succeeded, result.Message);
        Assert(result.Message.Contains("6개"), string.Format("복원 파일 수 표시: {0}", result.Message));
        var after = env.Tree();
        Assert(after.Remove("ConfigFile/extra.txt"), "백업에 없는 현재 파일이 삭제됨");
        AssertSameTree(original, after, "복원 후 원본");
        Assert(!Directory.Exists(AppPaths.TempRoot) || !Directory.EnumerateFileSystemEntries(AppPaths.TempRoot).Any(), "임시 폴더가 남음");
    }

    private static async Task TestRestoreSelected()
    {
        using var env = new TestEnv();
        var original = env.Tree();
        var record = await MakeBackup(env);
        env.Write("ConfigFile/settings.xml", "<Config>broken</Config>");
        File.Delete(env.P("_bin/lib.dll"));
        var mutated = env.Tree();

        var recovery = new RecoveryService();
        var bad = await recovery.RestoreAsync(Reload(env, record), env.Settings, new[] { "ConfigFile/settings.xml", "nope/missing.txt" });
        Assert(bad.Status == OperationStatus.Failed, string.Format("없는 파일 선택이 허용됨: {0}", bad.Message));
        AssertSameTree(mutated, env.Tree(), "실패한 선택 복원 후 원본");

        var result = await recovery.RestoreAsync(Reload(env, record), env.Settings, new[] { "ConfigFile/settings.xml" });
        Assert(result.Succeeded && result.Message.Contains("1개"), result.Message);
        var after = env.Tree();
        Assert(after["ConfigFile/settings.xml"] == original["ConfigFile/settings.xml"], "선택한 파일이 복원되지 않음");
        Assert(!after.ContainsKey("_bin/lib.dll"), "선택하지 않은 파일까지 복원됨");

        var none = await recovery.RestoreAsync(Reload(env, record), env.Settings, Array.Empty<string>());
        Assert(none.Status == OperationStatus.Failed, "빈 선택이 허용됨");
    }

    private static async Task TestOriginMismatch()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env);
        var other = env.Settings.Snapshot();
        other.TargetProjectName = "AnotherProject";
        var result = await new RecoveryService().RestoreAsync(Reload(env, record), other);
        Assert(result.Status == OperationStatus.Failed && result.Message.Contains("출처"), string.Format("출처 불일치가 차단되지 않음: {0}", result.Message));
    }

    private static async Task TestRestoreCancelRollback()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env);
        foreach (var file in env.Tree().Keys.ToList()) env.Write(file, string.Format("mutated {0}", file));
        var mutated = env.Tree();

        using var source = new CancellationTokenSource();
        var applied = false;
        var progress = new SyncProgress<OperationProgress>(item =>
        {
            if (item.Stage.Contains("원본에 적용") && item.Percent > 36) { applied = true; source.Cancel(); }
        });
        var result = await new RecoveryService().RestoreAsync(Reload(env, record), env.Settings, null, progress, source.Token);
        Assert(applied, "적용 단계에 도달하지 못해 취소를 시험하지 못함");
        Assert(result.Status == OperationStatus.Canceled, string.Format("취소 상태 {0}: {1}", result.Status, result.Message));
        AssertSameTree(mutated, env.Tree(), "취소 후 원본(롤백되어야 함)");
    }

    private static Task TestJournalRecovery()
    {
        using var env = new TestEnv();
        var target = env.P("ConfigFile/note.txt");
        var originalText = File.ReadAllText(target);

        var work = Path.Combine(AppPaths.JournalRoot, "crashed-restore");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "old-0"), originalText);
        File.WriteAllText(Path.Combine(work, "new-0"), "half-written restore");
        File.WriteAllText(target, "half-written restore"); // 복원 도중 강제 종료된 상태를 흉내
        var journal = string.Format(
            "{{\"DestinationRoot\":{0},\"Committed\":false,\"Entries\":[{{\"RelativePath\":\"ConfigFile/note.txt\",\"Existed\":true,\"Started\":true}}],\"CreatedDirectories\":[]}}",
            System.Text.Json.JsonSerializer.Serialize(env.Prog));
        File.WriteAllText(Path.Combine(work, "journal.json"), journal);

        var recovered = RestoreTransaction.RecoverPending();
        Assert(recovered == 1, string.Format("복구 건수 {0}", recovered));
        Assert(File.ReadAllText(target) == originalText, "저널 복구 후 원본이 되돌아오지 않음");
        Assert(!Directory.Exists(work), "복구 후 저널 폴더가 남음");
        return Task.CompletedTask;
    }

    private static async Task TestCompare()
    {
        using var env = new TestEnv();
        var full = await MakeBackup(env, BackupKind.FullZip);
        var selective = await MakeBackup(env, BackupKind.SelectiveFolders);

        env.Write("ConfigFile/settings.xml", string.Format("{0} ", File.ReadAllText(env.P("ConfigFile/settings.xml")))); // 공백 한 칸 추가
        File.Delete(env.P("_bin/lib.dll"));
        env.Write("ConfigFile/new.txt", "new");
        env.Write("Other/outside.txt", "outside selective scope");

        var comparison = new BackupComparisonService();
        var fullResult = await comparison.CompareAsync(Reload(env, full), env.Settings, null, CancellationToken.None);
        var fullMap = fullResult.Differences.ToDictionary(item => item.RelativePath, item => item.Status);
        Assert(fullMap["ConfigFile/settings.xml"] == FileDiffStatus.Changed, "공백 변경을 놓침");
        Assert(fullMap["_bin/lib.dll"] == FileDiffStatus.OnlyInBackup, "삭제된 파일을 놓침");
        Assert(fullMap["ConfigFile/new.txt"] == FileDiffStatus.OnlyInCurrent && fullMap["Other/outside.txt"] == FileDiffStatus.OnlyInCurrent, "새 파일을 놓침");
        Assert(fullMap.Count == 4, string.Format("전체 비교 차이 수 {0}", fullMap.Count));

        var selectiveResult = await comparison.CompareAsync(Reload(env, selective), env.Settings, null, CancellationToken.None);
        Assert(!selectiveResult.Differences.Any(item => item.RelativePath.StartsWith("Other/")), "선별 비교가 범위 밖 파일을 포함함");
        Assert(selectiveResult.Differences.Count == 3, string.Format("선별 비교 차이 수 {0}", selectiveResult.Differences.Count));

        using var source = new CancellationTokenSource();
        source.Cancel();
        var canceled = await comparison.CompareAsync(Reload(env, full), env.Settings, null, source.Token);
        Assert(canceled.IsCanceled, "비교 취소가 반영되지 않음");
    }

    private static async Task TestPreview()
    {
        using var env = new TestEnv();
        var record = await MakeBackup(env);
        var lines = File.ReadAllLines(env.P("ConfigFile/note.txt")).ToList();
        lines[9] = "line 10 changed";
        lines.Add("line 21");
        env.Write("ConfigFile/note.txt", string.Join("\n", lines));

        var comparison = new BackupComparisonService();
        var preview = await comparison.PreviewAsync(Reload(env, record), env.Settings, "ConfigFile/note.txt");
        Assert(preview.IsText && preview.RemovedCount == 2 && preview.AddedCount == 1,
            string.Format("diff 개수 제거 {0} / 추가 {1}: {2}", preview.RemovedCount, preview.AddedCount, preview.Message));
        Assert(preview.Lines.Any(line => line.Kind == DiffLineKind.Skipped), "동일 구간이 접히지 않음");
        Assert(preview.Lines.Any(line => line.Kind == DiffLineKind.Added && line.Text == "line 10"), "백업 줄 누락");

        var same = await comparison.PreviewAsync(Reload(env, record), env.Settings, "ConfigFile/sub/other.xml");
        Assert(same.IsText && same.Message.Contains("동일"), string.Format("동일 파일 안내: {0}", same.Message));

        File.WriteAllBytes(env.P("_bin/lib.dll"), new byte[] { 1, 0, 2, 0 });
        var binary = await comparison.PreviewAsync(Reload(env, record), env.Settings, "_bin/lib.dll");
        Assert(!binary.IsText && binary.Message.Contains("바이너리"), "바이너리 파일 안내 없음");
    }

    private static async Task TestXml()
    {
        using var env = new TestEnv();
        var first = await MakeBackup(env);
        var original = File.ReadAllBytes(env.P("ConfigFile/settings.xml"));

        env.Write("ConfigFile/settings.xml", "<Config><Item name=\"a\">99</Item><Item name=\"b\">2</Item><Section><Value>y</Value></Section></Config>");
        File.Delete(env.P("ConfigFile/sub/other.xml"));
        env.Write("ConfigFile/added.xml", "<Added/>");

        var xml = new XmlComparisonService();
        var differences = await xml.CompareAsync(env.Settings, null, Reload(env, first));
        var changes = differences.Where(item => item.Kind == XmlDifferenceKind.ValueChanged).ToList();
        Assert(changes.Count == 2 && changes.All(item => item.RelativeFilePath == "ConfigFile/settings.xml"), string.Format("값 차이 {0}건", changes.Count));
        Assert(changes.Any(item => item.CurrentValue == "99" && item.BackupValue == "1"), "값 99→1 차이 없음");
        Assert(changes.Any(item => item.CurrentValue == "y" && item.BackupValue == "x"), "값 y→x 차이 없음");
        Assert(!changes.Any(item => item.DisplayPath.Contains("{}")), "표시용 경로에 빈 namespace 가 남음");
        Assert(differences.Any(item => item.Kind == XmlDifferenceKind.ExistsOnlyInBackup && item.RelativeFilePath == "ConfigFile/sub/other.xml"), "백업에만 있는 XML 누락");
        Assert(differences.Any(item => item.Kind == XmlDifferenceKind.ExistsOnlyInCurrent && item.RelativeFilePath == "ConfigFile/added.xml"), "현재에만 있는 XML 누락");

        var onlyCurrent = await xml.ApplySelectedAsync(env.Settings, Reload(env, first), differences.Where(item => item.Kind == XmlDifferenceKind.ExistsOnlyInCurrent));
        Assert(onlyCurrent.Status == OperationStatus.Failed, "현재에만 있는 파일이 복원 대상으로 허용됨");

        // 비교 후 현재 파일이 바뀌면 차단
        var stale = differences.Where(item => item.RelativeFilePath == "ConfigFile/settings.xml").ToList();
        File.AppendAllText(env.P("ConfigFile/settings.xml"), "<!-- edited after compare -->");
        var blocked = await xml.ApplySelectedAsync(env.Settings, Reload(env, first), stale);
        Assert(blocked.Status == OperationStatus.Failed && blocked.Message.Contains("변경"), string.Format("비교 후 변경이 차단되지 않음: {0}", blocked.Message));

        // 다시 비교해서 적용하면 백업 바이트와 동일해진다.
        differences = await xml.CompareAsync(env.Settings, null, Reload(env, first));
        var apply = await xml.ApplySelectedAsync(env.Settings, Reload(env, first), differences.Where(item => item.RelativeFilePath == "ConfigFile/settings.xml"));
        Assert(apply.Succeeded, apply.Message);
        Assert(File.ReadAllBytes(env.P("ConfigFile/settings.xml")).AsSpan().SequenceEqual(original), "적용 후 바이트가 백업과 다름");
        Assert(!File.Exists(env.P("ConfigFile/sub/other.xml")), "선택하지 않은 파일이 복원됨");

        // 백업 ↔ 백업 비교: 적용은 항상 차단(기준이 현재 파일이 아님)
        var second = await MakeBackup(env);
        var between = await xml.CompareAsync(env.Settings, Reload(env, second), Reload(env, first));
        Assert(between.Count > 0, "백업끼리 비교에서 차이를 못 찾음");
        var noApply = await xml.ApplySelectedAsync(env.Settings, Reload(env, first), between.Where(item => item.Kind == XmlDifferenceKind.ValueChanged));
        Assert(noApply.Status == OperationStatus.Failed, "백업끼리 비교 결과가 적용됨");
    }

    private static BackupRecord FakeRecord(string root, DateTime at, string suffix = "")
    {
        var name = string.Format("{0:yyyyMMdd} - {0:HHmm}{1}.zip", at, suffix);
        var path = Path.Combine(root, name);
        File.WriteAllBytes(path, new byte[10]);
        return new BackupRecord { CreatedAt = at, Kind = BackupKind.FullZip, FullPath = path, FileName = name, SizeBytes = 10 };
    }

    private static Task TestRetentionPlan()
    {
        using var env = new TestEnv();
        var now = new DateTime(2026, 12, 17, 12, 0, 0);
        var records = Enumerable.Range(0, 5).Select(i => FakeRecord(env.Backup, now.AddDays(-i * 10).AddMinutes(i))).ToList();

        var byCount = RetentionService.Plan(records, new RetentionPolicy { Enabled = true, KeepLatestCount = 2, KeepDays = 0 }, now);
        Assert(byCount.Count == 3 && !byCount.Contains(records[0]) && !byCount.Contains(records[1]), string.Format("개수 기준 대상 {0}건", byCount.Count));

        var byDays = RetentionService.Plan(records, new RetentionPolicy { Enabled = true, KeepLatestCount = 0, KeepDays = 25 }, now);
        Assert(byDays.Count == 2 && byDays.All(item => (now - item.CreatedAt).TotalDays > 25), string.Format("기간 기준 대상 {0}건", byDays.Count));

        var strict = RetentionService.Plan(records, new RetentionPolicy { Enabled = true, KeepLatestCount = 0, KeepDays = 1 }, now);
        Assert(!strict.Contains(records[0]), "가장 최근 백업이 삭제 대상이 됨");
        var protectedList = RetentionService.Plan(records, new RetentionPolicy { Enabled = true, KeepLatestCount = 1, KeepDays = 0 }, now, records[2].FullPath);
        Assert(!protectedList.Contains(records[2]), "보호 지정한 백업이 삭제 대상이 됨");

        var applied = RetentionService.Apply(byCount, env.Backup);
        Assert(applied.DeletedCount == 3 && applied.Errors.Count == 0 && applied.FreedBytes == 30, string.Format("삭제 {0} 오류 {1}", applied.DeletedCount, applied.Errors.Count));
        Assert(File.Exists(records[0].FullPath) && !File.Exists(records[4].FullPath), "삭제 결과가 계획과 다름");

        // 안전장치: 백업 폴더 밖, 이름 규칙 밖
        var outside = Path.Combine(env.Root, "important.txt");
        File.WriteAllText(outside, "keep");
        var outsideRecord = new BackupRecord { CreatedAt = now, Kind = BackupKind.FullZip, FullPath = outside, FileName = "important.txt" };
        var result = RetentionService.Apply(new[] { outsideRecord }, env.Backup);
        Assert(result.DeletedCount == 0 && result.Errors.Count == 1 && File.Exists(outside), "백업 폴더 밖 파일이 삭제됨");
        var badName = Path.Combine(env.Backup, "notes.txt");
        File.WriteAllText(badName, "keep");
        var badRecord = new BackupRecord { CreatedAt = now, Kind = BackupKind.FullZip, FullPath = badName, FileName = "notes.txt" };
        Assert(RetentionService.Apply(new[] { badRecord }, env.Backup).DeletedCount == 0 && File.Exists(badName), "이름 규칙 밖 파일이 삭제됨");
        return Task.CompletedTask;
    }

    private static async Task TestRetentionOnBackup()
    {
        using var env = new TestEnv();
        env.Settings.Retention = new RetentionPolicy { Enabled = true, KeepLatestCount = 2, KeepDays = 0 };
        BackupRecord? last = null;
        string lastMessage = string.Empty;
        var catalog = new BackupCatalogService();
        var backup = new BackupService(catalog);
        for (var i = 0; i < 4; i++)
        {
            var (result, record) = await backup.CreateAsync(env.Settings, BackupKind.FullZip, string.Format("n{0}", i));
            Assert(result.Succeeded, result.Message);
            last = record;
            lastMessage = result.Message;
        }
        var remaining = catalog.Refresh(env.Backup).Values.SelectMany(list => list).ToList();
        Assert(remaining.Count == 2, string.Format("남은 백업 {0}개", remaining.Count));
        Assert(remaining.Any(item => item.FullPath == last!.FullPath), "방금 만든 백업이 정리됨");
        Assert(lastMessage.Contains("정리"), string.Format("정리 안내 없음: {0}", lastMessage));
    }

    private static Task TestSettings()
    {
        using var env = new TestEnv();
        var store = new SettingsService();
        var settings = env.Settings.Snapshot();
        settings.Retention = new RetentionPolicy { Enabled = true, KeepLatestCount = 7, KeepDays = 3 };
        settings.Schedule = new ScheduleSettings { Enabled = true, Frequency = ScheduleFrequency.Weekly, TimeOfDay = "03:30", DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Friday }, Kind = BackupKind.SelectiveFolders };
        settings.Theme = "Dark";
        store.Save(settings);
        var loaded = store.Load();
        Assert(loaded.TargetProjectName == "TestProj" && loaded.Theme == "Dark", "기본 항목 복원 실패");
        Assert(loaded.Retention.KeepLatestCount == 7 && loaded.Schedule.Frequency == ScheduleFrequency.Weekly &&
               loaded.Schedule.Kind == BackupKind.SelectiveFolders && loaded.Schedule.DaysOfWeek.Single() == DayOfWeek.Friday, "열거형/하위 객체 복원 실패");
        Assert(loaded.SelectiveFolderNames.Count == 2, string.Format("선별 폴더가 중복 누적됨: {0}", loaded.SelectiveFolderNames.Count));
        store.Save(loaded);
        Assert(store.Load().SelectiveFolderNames.Count == 2, "저장을 반복하자 선별 폴더가 불어남");

        var copy = settings.Snapshot();
        copy.SelectiveFolderNames.Add("Extra");
        copy.Retention.KeepDays = 99;
        Assert(settings.SelectiveFolderNames.Count == 2 && settings.Retention.KeepDays == 3, "스냅샷이 원본과 공유됨");

        Assert(settings.Validate().Count == 0, string.Format("정상 설정 검증 오류: {0}", string.Join("/", settings.Validate())));
        Assert(new AppSettings().Validate().Count >= 4, "빈 설정이 통과됨");
        var parent = settings.Snapshot();
        parent.BackupRootPath = env.Root;
        Assert(parent.Validate().Any(error => error.Contains("상위")), "원본의 상위 폴더 백업 위치가 허용됨");
        var outsideExe = settings.Snapshot();
        outsideExe.SourceRootPath = env.P("ConfigFile");
        Assert(outsideExe.Validate().Any(error => error.Contains("실행 파일")), "원본 밖 실행 파일이 허용됨");
        var badFolder = settings.Snapshot();
        badFolder.SelectiveFolderNames = new List<string> { "..\\escape", "ok", "OK" };
        Assert(badFolder.Validate().Count >= 2, "잘못된/중복 선별 폴더가 허용됨");
        var retention = settings.Snapshot();
        retention.Retention = new RetentionPolicy { Enabled = true, KeepLatestCount = 0, KeepDays = 0 };
        Assert(retention.Validate().Any(error => error.Contains("보존")), "무의미한 보존 정책이 허용됨");

        var legacy = Path.Combine(env.Root, "PCBackupSettings.xml");
        File.WriteAllText(legacy, string.Concat(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><PCBackupSettings xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">",
            "<TargetProjectName>A4_SIP#2</TargetProjectName><ExecutablePath>D:\\_program\\1. CIM\\_bin\\SDC.A6.BIP.UV.exe</ExecutablePath>",
            "<BackupRootPath>D:\\_program\\_backup</BackupRootPath><SelectiveFolderNames><Name>_bin</Name><Name>ConfigFile</Name></SelectiveFolderNames>",
            "<AutoBackupBeforeRestore>true</AutoBackupBeforeRestore></PCBackupSettings>"));
        var imported = store.ImportLegacyXml(legacy, settings);
        Assert(imported.TargetProjectName == "A4_SIP#2" && imported.BackupRootPath == "D:\\_program\\_backup" && imported.AutoBackupBeforeRestore, "XML 가져오기 값 오류");
        Assert(imported.SelectiveFolderNames.SequenceEqual(new[] { "_bin", "ConfigFile" }), "XML 선별 폴더 가져오기 오류");
        Assert(imported.GetSourceRoot() == "D:\\_program\\1. CIM", string.Format("원본 루트 추론 오류: {0}", imported.GetSourceRoot()));
        Assert(imported.Retention.KeepLatestCount == 7, "가져오기가 새 기능 옵션을 덮어씀");

        File.WriteAllText(legacy, "<Other/>");
        var rejected = false;
        try { store.ImportLegacyXml(legacy, settings); } catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "다른 XML 이 가져오기됨");
        return Task.CompletedTask;
    }

    private static Task TestSchedulerArguments()
    {
        var daily = SchedulerService.BuildCreateArguments(new ScheduleSettings { Frequency = ScheduleFrequency.Daily, TimeOfDay = "2:05", Kind = BackupKind.FullZip }, "C:\\Apps\\PC_Backup2.0.exe");
        Assert(daily.SequenceEqual(new[] { "/Create", "/F", "/TN", SchedulerService.TaskName, "/TR", "\"C:\\Apps\\PC_Backup2.0.exe\" --backup full", "/SC", "DAILY", "/ST", "02:05" }),
            string.Join(" | ", daily));
        var weekly = SchedulerService.BuildCreateArguments(new ScheduleSettings
        {
            Frequency = ScheduleFrequency.Weekly, TimeOfDay = "23:00", Kind = BackupKind.SelectiveFolders,
            DaysOfWeek = new List<DayOfWeek> { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Friday }
        }, "C:\\x.exe");
        Assert(weekly.Contains("MON,FRI,SUN") && weekly.Any(item => item.EndsWith("--backup selective")), string.Join(" | ", weekly));
        var threw = false;
        try { SchedulerService.BuildCreateArguments(new ScheduleSettings { TimeOfDay = "bad" }, "x"); } catch (ArgumentException) { threw = true; }
        Assert(threw, "잘못된 시각이 허용됨");
        return Task.CompletedTask;
    }

    private static async Task TestCli()
    {
        using var env = new TestEnv();
        new SettingsService().Save(env.Settings);

        var output = new StringWriter();
        Assert(CliRunner.IsCliInvocation(new[] { "--backup", "full" }) && !CliRunner.IsCliInvocation(Array.Empty<string>()), "CLI 판별 오류");
        var code = await CliRunner.RunAsync(new[] { "--backup", "full", "--suffix", "nightly" }, output);
        Assert(code == CliRunner.ExitSuccess, string.Format("종료 코드 {0}: {1}", code, output));
        Assert(Directory.GetFiles(env.Backup, "*nightly*.zip").Length == 1, "CLI 백업 파일이 없음");

        Assert(await CliRunner.RunAsync(new[] { "--verify-latest" }, new StringWriter()) == CliRunner.ExitSuccess, "최근 백업 검증 실패");
        Assert(await CliRunner.RunAsync(new[] { "--backup", "bogus" }, new StringWriter()) == CliRunner.ExitUsage, "사용법 오류 코드가 아님");
        Assert(CliRunner.IsCliInvocation(new[] { "--bogus" }) && await CliRunner.RunAsync(new[] { "--bogus" }, new StringWriter()) == CliRunner.ExitUsage, "알 수 없는 옵션이 사용법 오류로 끝나지 않음");
        Assert(await CliRunner.RunAsync(new[] { "--backup", "selective" }, new StringWriter()) == CliRunner.ExitSuccess, "선별 CLI 백업 실패");
        Assert(await CliRunner.RunAsync(new[] { "--retention" }, new StringWriter()) == CliRunner.ExitSuccess, "보존 정책 CLI 실패");

        var broken = env.Settings.Snapshot();
        broken.BackupRootPath = string.Empty;
        new SettingsService().Save(broken);
        Assert(await CliRunner.RunAsync(new[] { "--backup", "full" }, new StringWriter()) == CliRunner.ExitFailure, "잘못된 설정인데 성공 코드를 반환함");
    }

    private static Task TestCoordinator()
    {
        using var env = new TestEnv();
        using var outer = OperationCoordinator.Acquire(env.Prog, env.Backup);
        using (var nested = OperationCoordinator.Acquire(env.Prog))
            Assert(OperationCoordinator.HasActiveOperations, "활성 작업 표시 오류");

        Exception? failure = null;
        using (ExecutionContext.SuppressFlow())
        {
            var thread = new Thread(() =>
            {
                try { using var other = OperationCoordinator.Acquire(env.Prog); }
                catch (Exception exception) { failure = exception; }
            });
            thread.Start();
            thread.Join();
        }
        Assert(failure is InvalidOperationException, "같은 경로 동시 작업이 차단되지 않음");
        return Task.CompletedTask;
    }

    private static Task TestZipTraversal()
    {
        using var env = new TestEnv();
        var zip = Path.Combine(env.Root, "evil.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in new[] { ("good.txt", "ok"), ("../evil.txt", "pwned") })
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        var destination = Path.Combine(env.Root, "extract");
        var rejected = false;
        try { ZipExtraction.SafeExtractToDirectory(zip, destination); } catch (InvalidDataException) { rejected = true; }
        Assert(rejected, "경로 이탈 ZIP 이 거부되지 않음");
        Assert(!File.Exists(Path.Combine(env.Root, "evil.txt")), "경로 이탈 파일이 생성됨");
        return Task.CompletedTask;
    }

    private static async Task TestLegacyFolder()
    {
        using var env = new TestEnv();
        var original = env.Tree();
        var legacy = Path.Combine(env.Backup, "20250101 - 1200_files");
        foreach (var relative in new[] { "_bin/App.exe", "_bin/lib.dll", "ConfigFile/settings.xml" })
        {
            var target = Path.Combine(legacy, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(env.P(relative), target);
        }
        env.Write("ConfigFile/settings.xml", "<Config>changed</Config>");
        File.Delete(env.P("_bin/lib.dll"));

        var records = new BackupCatalogService().Refresh(env.Backup).Values.SelectMany(list => list).ToList();
        Assert(records.Count == 1 && records[0].Kind == BackupKind.SelectiveFolders && records[0].Manifest is null && records[0].IsFolder, "구버전 폴더 백업을 인식하지 못함");
        Assert(records[0].CreatedAt == new DateTime(2025, 1, 1, 12, 0, 0), "구버전 폴더 시각 오류");

        var compare = await new BackupComparisonService().CompareAsync(records[0], env.Settings, null, CancellationToken.None);
        Assert(compare.Differences.Count(item => item.Status != FileDiffStatus.OnlyInCurrent) == 2, "구버전 폴더 비교 오류");
        var result = await new RecoveryService().RestoreAsync(records[0], env.Settings);
        Assert(result.Succeeded, result.Message);
        AssertSameTree(original, env.Tree(), "구버전 폴더 복원 후 원본");
        var verify = await new BackupService(new BackupCatalogService()).VerifyAsync(records[0]);
        Assert(verify.Status == OperationStatus.PartialSuccess, string.Format("구버전 검증 상태 {0}", verify.Status));
    }

    private static async Task TestJunction()
    {
        using var env = new TestEnv();
        var link = env.P("ConfigFile/linked");
        var info = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            Arguments = string.Format("/c mklink /J \"{0}\" \"{1}\"", link, env.P("Other"))
        };
        using (var process = Process.Start(info)!) { await process.WaitForExitAsync(); }
        Assert(Directory.Exists(link), "테스트용 junction 을 만들지 못함");

        var (result, _) = await new BackupService(new BackupCatalogService()).CreateAsync(env.Settings, BackupKind.FullZip);
        Assert(result.Status == OperationStatus.Failed && result.Message.Contains("연결 경로"), string.Format("junction 이 거부되지 않음: {0}", result.Message));
        Assert(env.BackupEntryCount == 0, "거부 후 파일이 남음");
        Directory.Delete(link); // junction 만 제거(대상 폴더 보존)
        Assert(File.Exists(env.P("Other/readme.txt")), "junction 제거가 대상 폴더를 지움");
    }

    private static Task TestDiffUtilities()
    {
        var segments = TextDiff.Compute("abcdef", "abXdef");
        Assert(segments.Any(s => s.Kind == TextDiff.SegmentKind.RemovedFromLeft && s.Text == "c") &&
               segments.Any(s => s.Kind == TextDiff.SegmentKind.AddedInRight && s.Text == "X"), "문자 diff 오류");
        Assert(TextDiff.Compute("same", "same").Single().Kind == TextDiff.SegmentKind.Equal, "동일 문자열 diff 오류");

        var current = LineDiff.SplitLines("a\r\nb\r\nc\r\n");
        Assert(current.Length == 3, string.Format("줄 분리 {0}", current.Length));
        var lines = LineDiff.Compute(new[] { "a", "b", "c", "d" }, new[] { "a", "x", "c", "d" }, 1, out var added, out var removed);
        Assert(added == 1 && removed == 1, "줄 diff 개수 오류");
        var big = Enumerable.Range(0, 60).Select(i => string.Format("l{0}", i)).ToArray();
        var changed = big.ToArray();
        changed[30] = "changed";
        var collapsed = LineDiff.Compute(big, changed, 2, out _, out _);
        Assert(collapsed.Count(l => l.Kind == DiffLineKind.Skipped) == 2 && collapsed.Count < 15, string.Format("접기 오류 {0}", collapsed.Count));
        Assert(LineDiff.Compute(Array.Empty<string>(), Array.Empty<string>(), 3, out _, out _).Count == 0, "빈 입력 처리 오류");
        Assert(lines.Count > 0, "빈 결과");
        return Task.CompletedTask;
    }

    private static Task TestServiceHub()
    {
        using var env = new TestEnv();
        // 앞선 테스트가 남긴 설정과 무관하게, 원본 루트가 비어 있는(추론 방식) 설정에서 시작한다.
        new SettingsService().Save(new AppSettings
        {
            TargetProjectName = "Before", ExecutablePath = env.Settings.ExecutablePath, BackupRootPath = env.Backup,
            SelectiveFolderNames = new List<string> { "_bin", "ConfigFile" }
        });
        var hub = new ServiceHub();
        var changes = 0;
        hub.SettingsChanged += (_, _) => changes++;
        var busyEvents = 0;
        hub.BusyChanged += (_, _) => busyEvents++;

        hub.UpdateSettings(settings => { settings.TargetProjectName = "HubProj"; settings.Theme = "Dark"; });
        Assert(changes == 1 && hub.Current.TargetProjectName == "HubProj", "설정 변경 알림 오류");
        Assert(hub.Current.SourceRootPath == string.Empty, "UpdateSettings 가 추론된 소스 루트를 고정함");
        Assert(new SettingsService().Load().Theme == "Dark", "설정이 디스크에 저장되지 않음");

        Assert(!hub.IsBusy, "초기 상태가 작업 중");
        using (var first = hub.BeginOperation("백업"))
        using (var second = hub.BeginOperation("검증"))
        {
            Assert(hub.IsBusy && hub.BusyName == "검증", "작업 중 표시 오류");
            second.Dispose();
            Assert(hub.IsBusy, "중첩 작업 해제 후에도 작업 중이어야 함");
        }
        Assert(!hub.IsBusy && hub.BusyName.Length == 0 && busyEvents == 4, string.Format("작업 종료 표시 오류 (이벤트 {0})", busyEvents));
        return Task.CompletedTask;
    }

    private static async Task TestLog()
    {
        var log = new LogManager();
        log.LogResult("Backup", OperationResult.Success("로그 테스트 성공"));
        log.LogResult("Restore", OperationResult.Failure("로그 테스트 실패", new InvalidOperationException("boom")));
        log.LogResult("Backup", OperationResult.Canceled("로그 테스트 취소"));
        log.LogInfo("일반 정보", "Info");
        log.LogError("오류 메시지", new IOException("disk"), "Error");

        var entries = log.ReadRecent(50);
        Assert(entries.Any(e => e.Message.Contains("로그 테스트 성공") && e.Level == "INFO" && e.Operation == "Backup"), "성공 로그 없음");
        Assert(entries.Any(e => e.Message.Contains("로그 테스트 실패") && e.Level == "ERROR"), "실패 로그 없음");
        Assert(entries.Any(e => e.Message.Contains("Canceled")), "취소 상태 로그 없음");
        Assert(entries.Count == entries.OrderByDescending(e => e.Timestamp).Count() && log.ReadRecent(2).Count == 2, "정렬/개수 제한 오류");
        Assert(LogManager.LastWriteError.Length == 0, string.Format("로그 쓰기 오류: {0}", LogManager.LastWriteError));

        var zip = Path.Combine(Path.GetTempPath(), string.Format("diag-{0}.zip", Guid.NewGuid().ToString("N")));
        try
        {
            log.ExportDiagnostics(zip);
            using var archive = ZipFile.OpenRead(zip);
            Assert(archive.Entries.Any(e => e.Name.EndsWith(".jsonl")) && archive.GetEntry("runtime.txt") is not null, "진단 ZIP 구성 오류");
        }
        finally { File.Delete(zip); }
        await Task.CompletedTask;
    }

    private static async Task TestCatalogGrouping()
    {
        using var env = new TestEnv();
        var catalog = new BackupCatalogService();
        var day1 = new DateTime(2026, 12, 1, 9, 0, 0);
        var day2 = new DateTime(2026, 12, 2, 9, 0, 0);
        FakeRecord(env.Backup, day1);
        FakeRecord(env.Backup, day1.AddHours(3));
        var third = FakeRecord(env.Backup, day2);

        var result = await catalog.RefreshAsync(env.Backup);
        Assert(result.Count == 2 && catalog.GetByDate(day1).Count == 2 && catalog.GetByDate(day2).Count == 1, "날짜별 그룹 오류");
        Assert(catalog.GetByDate(day1)[0].CreatedAt > catalog.GetByDate(day1)[1].CreatedAt, "같은 날 정렬이 최신순이 아님");
        Assert(catalog.GetAll().Count == 3 && catalog.GetAll()[0].FullPath == third.FullPath, "전체 목록 정렬 오류");
        Assert(catalog.GetByDate(new DateTime(2026, 1, 1)).Count == 0, "없는 날짜 조회 오류");

        RetentionService.DeleteBackup(third, env.Backup);
        Assert((await catalog.RefreshAsync(env.Backup)).Count == 1, "삭제 후 목록 갱신 오류");
        Assert((await catalog.RefreshAsync(Path.Combine(env.Root, "missing"))).Count == 0, "없는 폴더 처리 오류");
    }
}
