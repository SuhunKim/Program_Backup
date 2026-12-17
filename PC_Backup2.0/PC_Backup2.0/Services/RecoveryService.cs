using System.Diagnostics;

namespace PC_Backup2.Services;

/// <summary>복원(전체/선택 파일)과 대상 프로그램 프로세스 처리(확인·종료·재실행)를 맡는다.</summary>
public sealed class RecoveryService
{
    /// <summary>
    /// 이름만으로 매칭하면 무관한 프로세스를 종료할 수 있으므로, 실행 파일 경로(MainModule.FileName)가
    /// 설정된 ExecutablePath 와 일치하는 것만 대상으로 삼는다. 경로를 확인할 수 없는 프로세스는 제외한다.
    /// </summary>
    public IReadOnlyList<Process> GetRunningTargetProcesses(AppSettings settings)
    {
        var processName = Path.GetFileNameWithoutExtension(settings.ExecutablePath);
        if (string.IsNullOrWhiteSpace(processName)) return Array.Empty<Process>();

        var targetPath = Path.GetFullPath(settings.ExecutablePath);
        var matched = new List<Process>();
        foreach (var process in Process.GetProcessesByName(processName))
        {
            if (process.Id == Environment.ProcessId) { process.Dispose(); continue; }

            bool isTarget;
            try { isTarget = string.Equals(process.MainModule?.FileName, targetPath, StringComparison.OrdinalIgnoreCase); }
            catch { isTarget = false; }

            if (isTarget) matched.Add(process);
            else process.Dispose();
        }
        return matched;
    }

    /// <summary>정상 종료(CloseMainWindow)를 5초 기다리고, 끝나지 않으면 강제 종료한다.</summary>
    public async Task<OperationResult> StopProcessesAsync(IEnumerable<Process> processes)
    {
        try
        {
            foreach (var process in processes)
            {
                using (process)
                {
                    if (process.HasExited) continue;
                    process.CloseMainWindow();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await process.WaitForExitAsync(timeout.Token); }
                    catch (OperationCanceledException)
                    {
                        process.Kill(true);
                        await process.WaitForExitAsync();
                    }
                }
            }
            return OperationResult.Success("실행 중인 대상 프로그램을 종료했습니다.");
        }
        catch (Exception exception)
        {
            return OperationResult.Failure(string.Format("대상 프로그램 종료에 실패했습니다.\n{0}", exception.Message), exception);
        }
    }

    // [Claude - 2026.12.17] 복원으로 종료한 대상 프로그램을 복원 후 다시 실행하는 옵션을 위한 시작 도우미.
    public OperationResult StartTarget(AppSettings settings)
    {
        try
        {
            if (!File.Exists(settings.ExecutablePath))
                return OperationResult.Failure(string.Format("실행 파일을 찾을 수 없습니다: {0}", settings.ExecutablePath));
            Process.Start(new ProcessStartInfo(settings.ExecutablePath)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(settings.ExecutablePath) ?? string.Empty
            })?.Dispose();
            return OperationResult.Success("대상 프로그램을 다시 실행했습니다.");
        }
        catch (Exception exception)
        {
            return OperationResult.Failure(string.Format("대상 프로그램을 실행하지 못했습니다.\n{0}", exception.Message), exception);
        }
    }

    /// <summary>
    /// 백업을 원본 루트에 덮어쓴다(백업에 없는 현재 파일은 삭제하지 않는다).
    /// onlyFiles 가 있으면 그 상대 경로의 파일만 복원한다. 해제하는 모든 파일은 manifest 의 SHA-256 과 대조한다.
    /// 쓰기는 RestoreTransaction 이 맡아 실패·취소 시 원상 복구한다.
    /// </summary>
    public async Task<OperationResult> RestoreAsync(BackupRecord record, AppSettings settings,
        IReadOnlyCollection<string>? onlyFiles = null, IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // 복원은 실행 파일까지 사라진 상황을 되살리는 기능이므로 실행 파일 존재 여부는 검사하지 않는다.
        settings = settings.Snapshot();
        var errors = settings.Validate(requireExecutableExists: false);
        if (errors.Count > 0) return OperationResult.Failure(string.Join(Environment.NewLine, errors));
        if (!File.Exists(record.FullPath) && !Directory.Exists(record.FullPath))
            return OperationResult.Failure("선택한 백업 파일을 찾을 수 없습니다.");

        var temporaryRoot = AppPaths.NewTempFolder();
        try
        {
            using var operation = OperationCoordinator.Acquire(settings.GetSourceRoot(), settings.BackupRootPath);
            return await Task.Run(() =>
            {
                var manifest = BackupManifestService.ValidateOrigin(record, settings);
                var wanted = onlyFiles is null
                    ? null
                    : new HashSet<string>(onlyFiles.Select(BackupManifestService.Normalize), StringComparer.OrdinalIgnoreCase);
                if (wanted is { Count: 0 }) return OperationResult.Failure("복원할 파일을 선택하세요.");

                Dictionary<string, string> sources;
                if (File.Exists(record.FullPath))
                {
                    var extracted = ZipExtraction.SafeExtractToDirectory(record.FullPath, temporaryRoot, cancellationToken,
                        new ProgressMap(progress, 0, 35, "백업을 해제하고 검증하는 중"),
                        wanted is null ? null : name => wanted.Contains(name),
                        manifest is null ? null : BackupManifestService.ToLookup(manifest));
                    if (wanted is not null && extracted != wanted.Count)
                        throw new InvalidDataException("선택한 파일 중 백업에 없는 항목이 있습니다.");
                    if (wanted is null && manifest is not null && extracted != manifest.Files.Count)
                        throw new InvalidDataException("백업 파일 수가 메타데이터와 다릅니다.");
                    sources = Directory.EnumerateFiles(temporaryRoot, "*", SearchOption.AllDirectories)
                        .ToDictionary(file => BackupManifestService.Normalize(Path.GetRelativePath(temporaryRoot, file)), file => file,
                            StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    // 구버전 폴더 백업: manifest 가 있으면 전체를 먼저 검증한다.
                    if (manifest is not null)
                        BackupManifestService.Verify(record.FullPath, manifest, cancellationToken, new ProgressMap(progress, 0, 35, "백업을 검증하는 중"));
                    using var session = ArchiveSession.Open(record.FullPath);
                    sources = session.RelativePaths
                        .Where(relative => wanted is null || wanted.Contains(relative))
                        .ToDictionary(relative => relative, relative => Path.Combine(record.FullPath, relative.Replace('/', Path.DirectorySeparatorChar)),
                            StringComparer.OrdinalIgnoreCase);
                }

                if (sources.Count == 0) return OperationResult.Failure("복원할 파일이 없습니다.");
                RestoreTransaction.Apply(sources, settings.GetSourceRoot(), new ProgressMap(progress, 35, 65, "원본에 적용하는 중"), cancellationToken);
                return OperationResult.Success(string.Format("복원이 완료되었습니다. (파일 {0}개)\n{1}", sources.Count, record.FileName));
            }, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Canceled("복원이 취소되었습니다. 변경된 파일은 원래대로 되돌렸습니다.");
        }
        catch (Exception exception)
        {
            return OperationResult.Failure(string.Format("복원 중 오류가 발생했습니다.\n{0}", exception.Message), exception);
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                try { Directory.Delete(temporaryRoot, true); }
                catch { /* OS가 잠근 임시 파일은 다음 정리 시 제거한다. */ }
            }
        }
    }
}
