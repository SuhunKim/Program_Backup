using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PC_Backup2.Services;

/// <summary>
/// 예약 백업을 Windows 작업 스케줄러(schtasks.exe)에 등록·해제한다. 등록되는 명령은 이 프로그램의
/// CLI 모드("PC_Backup2.0.exe --backup full|selective")이며, 현재 사용자 계정으로 로그온 상태에서 실행된다.
/// </summary>
public sealed class SchedulerService
{
    public const string TaskName = "PC_Backup2.0 AutoBackup";

    private static readonly Dictionary<DayOfWeek, string> DayCodes = new()
    {
        [DayOfWeek.Monday] = "MON", [DayOfWeek.Tuesday] = "TUE", [DayOfWeek.Wednesday] = "WED",
        [DayOfWeek.Thursday] = "THU", [DayOfWeek.Friday] = "FRI", [DayOfWeek.Saturday] = "SAT", [DayOfWeek.Sunday] = "SUN"
    };

    /// <summary>작업 스케줄러에 넘길 인자 목록을 만든다(실행하지 않는다 — 테스트와 미리보기용).</summary>
    public static IReadOnlyList<string> BuildCreateArguments(ScheduleSettings schedule, string executablePath)
    {
        if (!TimeSpan.TryParse(schedule.TimeOfDay, CultureInfo.InvariantCulture, out var time))
            throw new ArgumentException("예약 시각 형식이 올바르지 않습니다.");

        var command = string.Format("\"{0}\" --backup {1}", executablePath, schedule.Kind == BackupKind.FullZip ? "full" : "selective");
        var arguments = new List<string> { "/Create", "/F", "/TN", TaskName, "/TR", command };
        if (schedule.Frequency == ScheduleFrequency.Daily)
        {
            arguments.AddRange(new[] { "/SC", "DAILY" });
        }
        else
        {
            if (schedule.DaysOfWeek.Count == 0) throw new ArgumentException("주간 예약은 요일을 하나 이상 선택하세요.");
            arguments.AddRange(new[] { "/SC", "WEEKLY", "/D", string.Join(",", schedule.DaysOfWeek.Distinct().OrderBy(day => ((int)day + 6) % 7).Select(day => DayCodes[day])) });
        }
        arguments.AddRange(new[] { "/ST", string.Format("{0:00}:{1:00}", time.Hours, time.Minutes) });
        return arguments;
    }

    public async Task<OperationResult> RegisterAsync(ScheduleSettings schedule, string? executablePath = null)
    {
        try
        {
            var exe = executablePath ?? Environment.ProcessPath ?? string.Empty;
            if (!File.Exists(exe)) return OperationResult.Failure("실행 파일 경로를 확인할 수 없어 예약을 등록하지 못했습니다.");
            var (code, output) = await RunAsync(BuildCreateArguments(schedule, exe));
            return code == 0
                ? OperationResult.Success("작업 스케줄러에 예약 백업을 등록했습니다.")
                : OperationResult.Failure(string.Format("작업 스케줄러 등록에 실패했습니다. (종료 코드 {0})\n{1}", code, output));
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return OperationResult.Failure(string.Format("작업 스케줄러 등록에 실패했습니다.\n{0}", exception.Message), exception);
        }
    }

    public async Task<OperationResult> UnregisterAsync()
    {
        try
        {
            if (!await IsRegisteredAsync()) return OperationResult.Success("등록된 예약 백업이 없습니다.");
            var (code, output) = await RunAsync(new[] { "/Delete", "/F", "/TN", TaskName });
            return code == 0
                ? OperationResult.Success("작업 스케줄러에서 예약 백업을 해제했습니다.")
                : OperationResult.Failure(string.Format("예약 해제에 실패했습니다. (종료 코드 {0})\n{1}", code, output));
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return OperationResult.Failure(string.Format("예약 해제에 실패했습니다.\n{0}", exception.Message), exception);
        }
    }

    /// <summary>출력 언어와 무관하게 종료 코드만으로 등록 여부를 판단한다.</summary>
    public async Task<bool> IsRegisteredAsync()
    {
        try
        {
            var (code, _) = await RunAsync(new[] { "/Query", "/TN", TaskName });
            return code == 0;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(IEnumerable<string> arguments)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var info = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oem,
            StandardErrorEncoding = oem
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException("schtasks.exe 를 시작하지 못했습니다.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, string.Format("{0}{1}", await outputTask, await errorTask).Trim());
    }
}
