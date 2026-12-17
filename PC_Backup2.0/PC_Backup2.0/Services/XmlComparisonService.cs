using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace PC_Backup2.Services;

/// <summary>
/// 설정 XML 의 리프 요소 값과 속성을 현재↔백업 또는 백업↔백업으로 비교하고,
/// 선택한 XML 파일을 백업 내용으로 통째로 복원한다(복원 직전 현재/백업 해시를 다시 확인한다).
/// </summary>
public sealed class XmlComparisonService
{
    private const int MaximumXmlBytes = 8 * 1024 * 1024;

    /// <summary>sourceRecord 가 null 이면 "현재 파일"을 기준(Source)으로, 있으면 그 백업을 기준으로 삼는다.</summary>
    public async Task<IReadOnlyList<XmlDifference>> CompareAsync(
        AppSettings settings,
        BackupRecord? sourceRecord,
        BackupRecord destinationRecord,
        IProgress<OperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        settings = settings.Snapshot();
        using var operation = OperationCoordinator.Acquire(settings.GetSourceRoot(), settings.BackupRootPath);
        return await Task.Run(() => CompareCore(settings, sourceRecord, destinationRecord, progress, cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<XmlDifference> CompareCore(AppSettings settings, BackupRecord? sourceRecord,
        BackupRecord destinationRecord, IProgress<OperationProgress>? progress, CancellationToken token)
    {
        var folders = settings.GetSelectiveFolderNames();
        var fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        progress?.Report(new OperationProgress(0, "XML 파일을 읽는 중"));
        var sourceDocuments = FilterToSelectiveFolders(
            sourceRecord is null
                ? ReadCurrentXml(settings.GetSourceRoot(), settings.BackupRootPath, token, fingerprints)
                : ReadBackupXml(sourceRecord, token),
            folders);
        var destinationDocuments = FilterToSelectiveFolders(ReadBackupXml(destinationRecord, token), folders);
        var differences = new List<XmlDifference>();

        // 백업/복원은 Settings 의 선별 폴더만 다루는데, 전체 백업은 지정 안 된 폴더의 사본까지 담을 수 있다.
        // 위에서 걸러내므로 아래 비교는 항상 지금 Settings 기준으로 의미 있는 파일만 대상으로 한다.
        var relativePaths = sourceDocuments.Keys.Union(destinationDocuments.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        for (var index = 0; index < relativePaths.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var relativePath = relativePaths[index];
            sourceDocuments.TryGetValue(relativePath, out var sourceXml);
            destinationDocuments.TryGetValue(relativePath, out var destinationXml);
            progress?.Report(new OperationProgress(5 + (index + 1) * 95 / Math.Max(1, relativePaths.Count), "XML 값을 비교하는 중"));

            // 파일이 한쪽에만 있으면 필드 단위로 늘어놓지 않고 "존재 차이" 한 줄만 만든다.
            if (sourceXml is null || destinationXml is null)
            {
                differences.Add(new XmlDifference
                {
                    Kind = sourceXml is null ? XmlDifferenceKind.ExistsOnlyInBackup : XmlDifferenceKind.ExistsOnlyInCurrent,
                    RelativeFilePath = relativePath
                });
                continue;
            }

            Dictionary<string, string> sourceValues;
            Dictionary<string, string> destinationValues;
            try
            {
                sourceValues = FlattenXml(sourceXml, token);
                destinationValues = FlattenXml(destinationXml, token);
            }
            catch (Exception exception) when (exception is XmlException or InvalidDataException)
            {
                throw new InvalidDataException(string.Format("XML 비교 불가: {0}\n{1}", relativePath, exception.Message), exception);
            }

            foreach (var xmlPath in sourceValues.Keys.Union(destinationValues.Keys, StringComparer.Ordinal))
            {
                var hasSource = sourceValues.TryGetValue(xmlPath, out var sourceValue);
                var hasDestination = destinationValues.TryGetValue(xmlPath, out var destinationValue);
                if (hasSource && hasDestination && string.Equals(sourceValue, destinationValue, StringComparison.Ordinal)) continue;

                differences.Add(new XmlDifference
                {
                    Kind = XmlDifferenceKind.ValueChanged,
                    RelativeFilePath = relativePath,
                    XmlPath = xmlPath,
                    CurrentValue = hasSource ? sourceValue! : "(없음)",
                    BackupValue = hasDestination ? destinationValue! : "(없음)"
                });
            }
        }

        if (sourceRecord is null)
        {
            foreach (var item in differences)
            {
                item.ExpectedCurrentHash = fingerprints.TryGetValue(item.RelativeFilePath, out var hash) ? hash : "(missing)";
                item.ExpectedBackupTextHash = destinationDocuments.TryGetValue(item.RelativeFilePath, out var text) ? HashText(text) : null;
            }
        }

        return differences
            .OrderBy(item => item.Kind == XmlDifferenceKind.ValueChanged ? 0 : 1)
            .ThenBy(item => item.RelativeFilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.XmlPath, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// 선택한 차이점이 속한 XML 파일을 destinationRecord 의 내용으로 통째로 교체한다.
    /// 비교 이후 현재 파일이나 백업 파일이 바뀌었으면 차단하고, 쓰기는 RestoreTransaction 이 맡는다.
    /// </summary>
    public async Task<OperationResult> ApplySelectedAsync(AppSettings settings, BackupRecord destinationRecord,
        IEnumerable<XmlDifference> selected, IProgress<OperationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var stage = AppPaths.NewTempFolder();
        try
        {
            settings = settings.Snapshot();
            var currentRoot = settings.GetSourceRoot();
            using var operation = OperationCoordinator.Acquire(currentRoot, settings.BackupRootPath);
            var items = selected.Where(item => item.Kind != XmlDifferenceKind.ExistsOnlyInCurrent)
                .DistinctBy(item => item.RelativeFilePath, StringComparer.OrdinalIgnoreCase).ToList();
            if (items.Count == 0) return OperationResult.Failure("복원할 파일을 선택하세요.");

            return await Task.Run(() =>
            {
                var manifest = BackupManifestService.ValidateOrigin(destinationRecord, settings);
                var lookup = manifest is null ? null : BackupManifestService.ToLookup(manifest);
                Directory.CreateDirectory(stage);
                var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                using (var session = ArchiveSession.Open(destinationRecord.FullPath))
                {
                    foreach (var item in items)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var bytes = session.ReadBytes(item.RelativeFilePath, MaximumXmlBytes);
                        if (lookup is not null && (!lookup.TryGetValue(BackupManifestService.Normalize(item.RelativeFilePath), out var record) ||
                            !string.Equals(record.Sha256, Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase)))
                            throw new InvalidDataException(string.Format("백업 파일이 손상되었거나 변조되었습니다: {0}", item.RelativeFilePath));

                        using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
                        var xml = reader.ReadToEnd();
                        LoadXml(xml);
                        if (item.ExpectedBackupTextHash is null || HashText(xml) != item.ExpectedBackupTextHash)
                            throw new InvalidDataException("비교 후 백업 파일이 변경되었습니다. 다시 비교하세요.");
                        var stagedFile = Path.Combine(stage, sources.Count.ToString());
                        File.WriteAllBytes(stagedFile, bytes);
                        sources.Add(item.RelativeFilePath, stagedFile);
                    }
                }

                void ValidateCurrent()
                {
                    foreach (var item in items)
                    {
                        var target = PathSafety.ResolveChild(currentRoot, item.RelativeFilePath);
                        var hash = "(missing)";
                        if (File.Exists(target))
                        {
                            using var stream = File.OpenRead(target);
                            hash = Convert.ToHexString(SHA256.HashData(stream));
                        }
                        if (item.ExpectedCurrentHash is null || hash != item.ExpectedCurrentHash)
                            throw new InvalidDataException(string.Format("비교 후 현재 파일이 변경되었습니다: {0}. 다시 비교하세요.", item.RelativeFilePath));
                    }
                }

                ValidateCurrent();
                RestoreTransaction.Apply(sources, currentRoot, new ProgressMap(progress, 0, 100, "XML 파일을 복원하는 중"), cancellationToken, ValidateCurrent);
                return OperationResult.Success(string.Format("XML 파일 전체 복원 완료: {0}개", sources.Count));
            }, cancellationToken);
        }
        catch (OperationCanceledException) { return OperationResult.Canceled("파일 복원이 취소되었습니다."); }
        catch (Exception exception) { return OperationResult.Failure(string.Format("파일 복원 실패: {0}", exception.Message), exception); }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            catch { }
        }
    }

    private static string HashText(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static Dictionary<string, string> ReadCurrentXml(string sourceRoot, string backupRoot,
        CancellationToken token, Dictionary<string, string> fingerprints)
    {
        var documents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(sourceRoot)) return documents;

        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.xml", options))
        {
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(backupRoot) && PathSafety.IsSameOrChildPath(file, backupRoot)) continue;
            if (new FileInfo(file).Length > MaximumXmlBytes) throw new InvalidDataException(string.Format("XML 크기 제한 초과: {0}", file));
            var bytes = File.ReadAllBytes(file);
            var relative = BackupManifestService.Normalize(Path.GetRelativePath(sourceRoot, file));
            fingerprints[relative] = Convert.ToHexString(SHA256.HashData(bytes));
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            documents[relative] = reader.ReadToEnd();
        }
        return documents;
    }

    private static Dictionary<string, string> ReadBackupXml(BackupRecord record, CancellationToken token)
    {
        var documents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var session = ArchiveSession.Open(record.FullPath);
        foreach (var relative in session.RelativePaths.Where(path => path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            var bytes = session.ReadBytes(relative, MaximumXmlBytes);
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            documents[relative] = reader.ReadToEnd();
        }
        return documents;
    }

    private static Dictionary<string, string> FilterToSelectiveFolders(Dictionary<string, string> documents, IReadOnlyList<string> folders) =>
        documents.Where(entry => SelectiveFolderMatch.IsInsideAnyFolder(entry.Key, folders))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string> FlattenXml(string? xml, CancellationToken token)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(xml)) throw new InvalidDataException("XML 문서가 비어 있습니다.");
        var document = LoadXml(xml);
        if (document.DocumentElement is not null)
            VisitElement(document.DocumentElement, 1, string.Empty, values, token);
        return values;
    }

    /// <summary>
    /// sameNameIndex(같은 이름 형제 중 몇 번째)는 부모가 자식을 한 번 순회하며 미리 계산해 넘긴다(O(N)).
    /// namespace URI 를 키에 포함해 동명 노드·속성의 충돌을 막고, 매 요소마다 취소를 확인한다.
    /// </summary>
    private static void VisitElement(XmlElement element, int sameNameIndex, string parentPath,
        IDictionary<string, string> values, CancellationToken token, int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        if (depth > 256) throw new InvalidDataException("XML 중첩 깊이 제한을 초과했습니다.");
        var path = string.Format("{0}/{{{1}}}{2}[{3}]", parentPath, element.NamespaceURI, element.LocalName, sameNameIndex);
        foreach (XmlAttribute attribute in element.Attributes)
            values[string.Format("{0}/@{{{1}}}{2}", path, attribute.NamespaceURI, attribute.LocalName)] = attribute.Value;

        var childElements = element.ChildNodes.OfType<XmlElement>().ToList();
        if (childElements.Count == 0)
        {
            values[path] = element.InnerText;
            return;
        }

        var directText = string.Concat(element.ChildNodes.OfType<XmlNode>()
            .Where(node => node is XmlText or XmlCDataSection).Select(node => node.Value));
        if (!string.IsNullOrWhiteSpace(directText)) values[string.Format("{0}/text()", path)] = directText;

        var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var child in childElements)
        {
            var name = string.Format("{{{0}}}{1}", child.NamespaceURI, child.LocalName);
            nameCounts.TryGetValue(name, out var count);
            count++;
            nameCounts[name] = count;
            VisitElement(child, count, path, values, token, depth + 1);
        }
    }

    private static XmlDocument LoadXml(string xml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumXmlBytes };
        using var input = new StringReader(xml);
        using var reader = XmlReader.Create(input, settings);
        var document = new XmlDocument { XmlResolver = null };
        document.Load(reader);
        return document;
    }
}
