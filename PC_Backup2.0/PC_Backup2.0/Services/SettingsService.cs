using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace PC_Backup2.Services;

/// <summary>설정을 Config\PCBackupSettings.json 에 임시 파일 후 교체 방식으로 저장하고, 기존 PC_BackUp 의 XML 설정을 가져온다.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    private static readonly List<string> DefaultSelectiveFolderNames = new() { "_bin", "Config" };
    private readonly object m_oLock = new();

    public string SettingsFilePath => AppPaths.SettingsFile;

    public AppSettings Load()
    {
        lock (m_oLock)
        {
            if (!File.Exists(SettingsFilePath))
            {
                var defaults = new AppSettings { SelectiveFolderNames = new List<string>(DefaultSelectiveFolderNames) };
                Save(defaults);
                return defaults;
            }

            try
            {
                using var stream = new FileStream(SettingsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var settings = JsonSerializer.Deserialize<AppSettings>(stream, JsonOptions)
                    ?? throw new InvalidDataException("설정 파일이 비어 있습니다.");
                if (settings.SelectiveFolderNames.Count == 0)
                    settings.SelectiveFolderNames = new List<string>(DefaultSelectiveFolderNames);
                return settings;
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    string.Format("설정 파일을 읽을 수 없습니다.\n{0}\n{1}", SettingsFilePath, exception.Message), exception);
            }
        }
    }

    public void Save(AppSettings settings)
    {
        lock (m_oLock)
        {
            var folder = Path.GetDirectoryName(SettingsFilePath)
                ?? throw new InvalidOperationException("Config 폴더 경로를 확인할 수 없습니다.");
            Directory.CreateDirectory(folder);

            var temporaryPath = string.Format("{0}.{1}.tmp", SettingsFilePath, Guid.NewGuid().ToString("N"));
            try
            {
                using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, settings, JsonOptions);
                File.Move(temporaryPath, SettingsFilePath, true);
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
    }

    // [Claude - 2026.12.17] 기존 PC_BackUp 의 PCBackupSettings.xml 을 읽어 현재 설정에 반영할 값을 만든다.
    /// <summary>기존 PC_BackUp 이 저장한 XML 설정에서 경로·선별 폴더·복원 옵션을 가져온다. 새 기능 옵션은 current 값을 유지한다.</summary>
    public AppSettings ImportLegacyXml(string xmlPath, AppSettings current)
    {
        var document = XDocument.Load(xmlPath, LoadOptions.None);
        var root = document.Root ?? throw new InvalidDataException("XML 루트가 없습니다.");
        if (!string.Equals(root.Name.LocalName, "PCBackupSettings", StringComparison.Ordinal))
            throw new InvalidDataException("PC_BackUp 설정 파일(PCBackupSettings)이 아닙니다.");

        string Text(string name) => root.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim() ?? string.Empty;
        bool Flag(string name) => bool.TryParse(Text(name), out var value) && value;

        var imported = current.Snapshot();
        imported.TargetProjectName = Text("TargetProjectName");
        imported.ExecutablePath = Text("ExecutablePath");
        imported.SourceRootPath = Text("SourceRootPath");
        imported.BackupRootPath = Text("BackupRootPath");
        imported.AutoBackupBeforeRestore = Flag("AutoBackupBeforeRestore");
        imported.CompareBeforeRestore = Flag("CompareBeforeRestore");

        var names = root.Elements().FirstOrDefault(element => element.Name.LocalName == "SelectiveFolderNames")?
            .Elements().Select(element => element.Value.Trim()).Where(value => value.Length > 0).ToList();
        imported.SelectiveFolderNames = names is { Count: > 0 } ? names : new List<string>(DefaultSelectiveFolderNames);
        if (string.IsNullOrWhiteSpace(imported.SourceRootPath)) imported.SourceRootPath = imported.GetSourceRoot();
        return imported;
    }
}
