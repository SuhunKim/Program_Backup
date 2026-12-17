namespace PC_Backup2.Services;

/// <summary>
/// 창 없이 실행하는 명령줄 모드. 작업 스케줄러·BAT 에서 호출한다.
///   PC_Backup2.0.exe --backup full|selective [--suffix 이름]
///   PC_Backup2.0.exe --retention        (보존 정책만 지금 적용)
///   PC_Backup2.0.exe --verify-latest    (가장 최근 백업의 SHA-256 검증)
/// 종료 코드: 0 성공 / 1 실패 / 2 취소 / 64 사용법 오류. 결과는 작업 로그에도 기록된다.
/// </summary>
public static class CliRunner
{
    public const int ExitSuccess = 0;
    public const int ExitFailure = 1;
    public const int ExitCanceled = 2;
    public const int ExitUsage = 64;

    public static bool IsCliInvocation(string[] args) =>
        args.Any(arg => arg.StartsWith("--", StringComparison.Ordinal) || arg is "-h" or "/?");   // 알 수 없는 옵션도 창을 띄우지 않고 사용법 오류(64)로 끝낸다.

    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken token = default)
    {
        var log = new LogManager();
        if (args.Any(arg => arg is "--help" or "-h" or "/?"))
        {
            output.WriteLine("PC_Backup2.0.exe --backup full|selective [--suffix 이름] | --retention | --verify-latest");
            return ExitSuccess;
        }

        var settings = new SettingsService().Load();
        var catalog = new BackupCatalogService();
        var backup = new BackupService(catalog);

        if (args.Contains("--retention"))
        {
            catalog.Refresh(settings.BackupRootPath);
            var victims = RetentionService.Plan(catalog.GetAll(), settings.Retention, DateTime.Now);
            var applied = RetentionService.Apply(victims, settings.BackupRootPath);
            var summary = string.Format("보존 정책 적용: {0}개 삭제, {1} 확보, 실패 {2}건", applied.DeletedCount, ByteFormat.Format(applied.FreedBytes), applied.Errors.Count);
            log.LogInfo(summary, "Retention");
            output.WriteLine(summary);
            return applied.Errors.Count == 0 ? ExitSuccess : ExitFailure;
        }

        if (args.Contains("--verify-latest"))
        {
            var latest = catalog.Refresh(settings.BackupRootPath).Values.SelectMany(list => list).OrderByDescending(r => r.CreatedAt).FirstOrDefault();
            if (latest is null) { output.WriteLine("검증할 백업이 없습니다."); return ExitFailure; }
            var verified = await backup.VerifyAsync(latest, null, token);
            log.LogResult("Verify", verified);
            output.WriteLine(verified.Message);
            return verified.Succeeded ? ExitSuccess : verified.IsCanceled ? ExitCanceled : ExitFailure;
        }

        var index = Array.IndexOf(args, "--backup");
        var mode = index >= 0 && index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : string.Empty;
        if (mode is not ("full" or "selective"))
        {
            output.WriteLine("사용법: --backup full|selective");
            return ExitUsage;
        }

        var suffixIndex = Array.IndexOf(args, "--suffix");
        var suffix = suffixIndex >= 0 && suffixIndex + 1 < args.Length ? args[suffixIndex + 1] : string.Empty;
        var kind = mode == "full" ? BackupKind.FullZip : BackupKind.SelectiveFolders;

        var progress = new Progress<OperationProgress>(item => output.WriteLine(string.Format("{0,3}% {1}", item.Percent, item.Stage)));
        var (result, _) = await backup.CreateAsync(settings, kind, suffix, progress, token);
        log.LogResult("Backup(CLI)", result);
        output.WriteLine(result.Message);
        return result.Succeeded ? ExitSuccess : result.IsCanceled ? ExitCanceled : ExitFailure;
    }
}
