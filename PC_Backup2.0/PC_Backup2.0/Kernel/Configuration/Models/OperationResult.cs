namespace PC_Backup2
{

    public enum OperationStatus
    {
        Success,
        PartialSuccess,
        Canceled,
        Failed
    }

    public sealed class OperationFileError
    {
        public string Path { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    /// <summary>백업·복원·비교 같은 작업 하나의 결과. 취소와 실패를 구분하고 작업 ID로 로그를 추적한다.</summary>
    public sealed class OperationResult
    {
        public OperationStatus Status { get; init; }
        public string Message { get; init; } = string.Empty;
        public Exception? Exception { get; init; }
        public string OperationId { get; init; } = Guid.NewGuid().ToString("N");
        public IReadOnlyList<OperationFileError> Errors { get; init; } = Array.Empty<OperationFileError>();

        public bool Succeeded => Status is OperationStatus.Success or OperationStatus.PartialSuccess;
        public bool IsCanceled => Status == OperationStatus.Canceled;

        public static OperationResult Success(string message) =>
            new() { Status = OperationStatus.Success, Message = message };

        public static OperationResult Canceled(string message) =>
            new() { Status = OperationStatus.Canceled, Message = message };

        public static OperationResult Failure(string message, Exception? exception = null) =>
            new() { Status = OperationStatus.Failed, Message = message, Exception = exception };
    }

    /// <summary>
    /// 장시간 작업의 진행 상황. 퍼센트와 현재 단계 문구, 바이트 단위 진행(알 수 있을 때)을 함께 전달해
    /// 화면이 속도·남은 시간을 계산할 수 있게 한다.
    /// </summary>
    public readonly record struct OperationProgress(int Percent, string Stage, long BytesDone = 0, long BytesTotal = 0);

    /// <summary>서비스 내부의 0~100 진행률(IProgress&lt;int&gt;)을 전체 작업 진행률의 한 구간으로 옮겨 담는다.</summary>
    public sealed class ProgressMap : IProgress<int>
    {
        private readonly IProgress<OperationProgress>? m_oTarget;
        private readonly int m_iStart;
        private readonly int m_iSpan;
        private readonly string m_sStage;

        public ProgressMap(IProgress<OperationProgress>? target, int start, int span, string stage)
        {
            m_oTarget = target;
            m_iStart = start;
            m_iSpan = span;
            m_sStage = stage;
        }

        public void Report(int value)
        {
            var clamped = Math.Clamp(value, 0, 100);
            m_oTarget?.Report(new OperationProgress(m_iStart + clamped * m_iSpan / 100, m_sStage));
        }
    }

}
