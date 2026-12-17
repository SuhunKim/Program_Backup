namespace PC_Backup2.Services;

/// <summary>
/// 화면들이 공유하는 서비스 묶음과 현재 설정. 서비스 인스턴스는 한 번만 만들어 생성자로 전달한다(별도 DI 패키지 없음).
/// 설정이 저장되거나 백업 목록이 바뀌면 이벤트로 알려 각 화면이 스스로 갱신하게 한다.
/// </summary>
public sealed class ServiceHub
{
    private readonly object m_oBusyLock = new();
    private int m_iBusyCount;

    public SettingsService SettingsStore { get; } = new();
    public LogManager Log { get; } = new();
    public BackupCatalogService Catalog { get; } = new();
    public BackupService Backup { get; }
    public RecoveryService Recovery { get; } = new();
    public BackupComparisonService Comparison { get; } = new();
    public XmlComparisonService Xml { get; } = new();
    public SchedulerService Scheduler { get; } = new();

    public AppSettings Current { get; private set; }

    public event EventHandler? SettingsChanged;
    public event EventHandler? CatalogChanged;
    public event EventHandler? BusyChanged;

    public string BusyName { get; private set; } = string.Empty;
    public bool IsBusy => Volatile.Read(ref m_iBusyCount) > 0;

    public ServiceHub()
    {
        Backup = new BackupService(Catalog);
        Current = LoadOrDefault();
    }

    private AppSettings LoadOrDefault()
    {
        try { return SettingsStore.Load(); }
        catch (InvalidDataException exception)
        {
            Log.LogError("설정 파일을 읽지 못해 기본값으로 시작합니다.", exception);
            return new AppSettings { SelectiveFolderNames = new List<string> { "_bin", "Config" } };
        }
    }

    /// <summary>설정을 저장하고 모든 화면에 알린다.</summary>
    public void SaveSettings(AppSettings settings)
    {
        SettingsStore.Save(settings);
        Current = settings;
        SettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>복원 화면의 체크박스처럼 설정 일부만 바꿀 때: 현재 설정에 변경을 적용해 저장한다.</summary>
    public void UpdateSettings(Action<AppSettings> change)
    {
        var copy = Current.Snapshot();
        change(copy);
        // Snapshot 은 SourceRootPath 를 추론값으로 고정하므로, 원래 비어 있던 값은 그대로 둔다.
        if (string.IsNullOrWhiteSpace(Current.SourceRootPath)) copy.SourceRootPath = string.Empty;
        SaveSettings(copy);
    }

    public async Task<IReadOnlyList<BackupRecord>> RefreshCatalogAsync()
    {
        var catalog = await Catalog.RefreshAsync(Current.BackupRootPath);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return catalog.Values.SelectMany(list => list).OrderByDescending(record => record.CreatedAt).ToList();
    }

    public void NotifyCatalogChanged() => CatalogChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>진행 중인 작업을 표시한다. 반환된 객체를 Dispose 하면 해제된다. 중첩 호출을 허용한다.</summary>
    public IDisposable BeginOperation(string name)
    {
        lock (m_oBusyLock)
        {
            m_iBusyCount++;
            BusyName = name;
        }
        BusyChanged?.Invoke(this, EventArgs.Empty);
        return new BusyScope(this);
    }

    private void EndOperation()
    {
        lock (m_oBusyLock)
        {
            m_iBusyCount = Math.Max(0, m_iBusyCount - 1);
            if (m_iBusyCount == 0) BusyName = string.Empty;
        }
        BusyChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class BusyScope : IDisposable
    {
        private ServiceHub? m_oHub;
        public BusyScope(ServiceHub hub) { m_oHub = hub; }
        public void Dispose() { Interlocked.Exchange(ref m_oHub, null)?.EndOperation(); }
    }
}
