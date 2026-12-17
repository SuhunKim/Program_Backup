using System.Diagnostics;

namespace PC_Backup2;

/// <summary>
/// 장시간 작업의 진행 표시 상태: 퍼센트·현재 단계·속도·남은 시간. 서비스가 보내는 OperationProgress 를 받아
/// 화면에 바로 바인딩할 수 있는 문구로 바꾼다. Start() 로 초기화하고 Report 를 IProgress 대리자로 넘긴다.
/// </summary>
public sealed class ProgressTracker : ViewModelBase
{
    private readonly Stopwatch m_oWatch = new();
    private int m_iPercent;
    private string m_sStage = string.Empty;
    private string m_sSpeedText = string.Empty;
    private string m_sEtaText = string.Empty;
    private bool m_bIsActive;

    public int Percent { get => m_iPercent; private set => SetProperty(ref m_iPercent, value); }
    public string Stage { get => m_sStage; private set => SetProperty(ref m_sStage, value); }
    public string SpeedText { get => m_sSpeedText; private set => SetProperty(ref m_sSpeedText, value); }
    public string EtaText { get => m_sEtaText; private set => SetProperty(ref m_sEtaText, value); }
    public bool IsActive { get => m_bIsActive; private set => SetProperty(ref m_bIsActive, value); }
    public string PercentText => string.Format("{0}%", m_iPercent);
    public TimeSpan Elapsed => m_oWatch.Elapsed;

    // [Claude - 2026.12.17] 진행 표시 시작
    public void Start(string stage)
    {
        m_oWatch.Restart();
        Percent = 0;
        Stage = stage;
        SpeedText = string.Empty;
        EtaText = string.Empty;
        IsActive = true;
        OnPropertyChanged(nameof(PercentText));
    }

    public void Finish()
    {
        m_oWatch.Stop();
        IsActive = false;
    }

    // [Claude - 2026.12.17] 진행 값 반영 및 속도·남은 시간 계산
    public void Report(OperationProgress progress)
    {
        if (!m_bIsActive) return;
        // 퍼센트는 뒤로 가지 않게 한다(검증 단계에서 다시 0 부터 보고되는 경우 등).
        if (progress.Percent > m_iPercent) Percent = Math.Min(100, progress.Percent);
        if (!string.IsNullOrEmpty(progress.Stage)) Stage = progress.Stage;
        OnPropertyChanged(nameof(PercentText));

        var seconds = m_oWatch.Elapsed.TotalSeconds;
        if (seconds < 1.5)
        {
            SpeedText = string.Empty;
            EtaText = string.Empty;
            return;
        }

        if (progress.BytesTotal > 0 && progress.BytesDone > 0)
            SpeedText = string.Format("{0}/s", ByteFormat.Format((long)(progress.BytesDone / seconds)));

        if (m_iPercent >= 5 && m_iPercent < 100)
        {
            var remaining = seconds * (100 - m_iPercent) / m_iPercent;
            EtaText = string.Format("남은 시간 약 {0}", Format(TimeSpan.FromSeconds(remaining)));
        }
        else EtaText = string.Empty;
    }

    public static string Format(TimeSpan span)
    {
        if (span.TotalSeconds < 1) return "1초 미만";
        if (span.TotalMinutes < 1) return string.Format("{0}초", (int)span.TotalSeconds);
        if (span.TotalHours < 1) return string.Format("{0}분 {1}초", (int)span.TotalMinutes, span.Seconds);
        return string.Format("{0}시간 {1}분", (int)span.TotalHours, span.Minutes);
    }
}
