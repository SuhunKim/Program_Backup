namespace PC_Backup2;

/// <summary>"방금 전", "3시간 전" 같은 상대 시간 문구. 화면 곳곳의 시간 표기를 하나로 맞춘다.</summary>
public static class RelativeTime
{
    // [Claude - 2026.12.17] 상대 시간 문구 생성
    public static string Format(DateTime time, DateTime? now = null)
    {
        var span = (now ?? DateTime.Now) - time;
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return "방금 전";
        if (span.TotalMinutes < 60) return string.Format("{0}분 전", (int)span.TotalMinutes);
        if (span.TotalHours < 24) return string.Format("{0}시간 전", (int)span.TotalHours);
        if (span.TotalDays < 30) return string.Format("{0}일 전", (int)span.TotalDays);
        return time.ToString("yyyy-MM-dd");
    }
}
