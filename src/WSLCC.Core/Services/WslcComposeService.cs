using System.Runtime.CompilerServices;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Data;
using YamlDotNet.RepresentationModel;
using static WSLCC.Core.Services.ServiceSupport;

namespace WSLCC.Core.Services;

public sealed record ComposeServiceDefinition(
    string Name,
    string Image,
    string ContainerName,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> Environment,
    IReadOnlyList<string> Volumes,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string>? Command,
    string? Restart);

public sealed record ComposeProjectInfo(
    string Name,
    string FilePath,
    IReadOnlyList<ComposeServiceDefinition> Services);

public sealed record ComposeDeploymentResult(string Service, string ContainerName, bool Success, string? Error);

public sealed record ComposeServiceStatus(
    string Service,
    string ContainerName,
    string Image,
    string State,
    string Status,
    bool IsRunning)
{
    public bool IsMissing => State.Equals("missing", StringComparison.OrdinalIgnoreCase);
}

public sealed record ComposeProjectStatus(
    string Name,
    string? FilePath,
    IReadOnlyList<ComposeServiceStatus> Services)
{
    public int RunningCount => Services.Count(s => s.IsRunning);
}

public interface IWslcComposeService
{
    Task<ComposeProjectInfo> LoadProjectAsync(string composeFilePath, CancellationToken ct = default);
    Task<IReadOnlyList<ComposeDeploymentResult>> DeployAsync(string composeFilePath, IProgress<string>? progress = null, string? registryMirror = null, bool forcePull = false, CancellationToken ct = default);
    Task<IReadOnlyList<ComposeDeploymentResult>> DeployFromContentAsync(string content, string? composeFilePath, string? overrideProjectName = null, IProgress<string>? progress = null, string? registryMirror = null, bool forcePull = false, CancellationToken ct = default);
    Task<IReadOnlyList<string>> StopAsync(string composeFilePath, IProgress<string>? progress = null, CancellationToken ct = default);
    Task<IReadOnlyList<ComposeProjectStatus>> ListProjectsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<string>> StopProjectAsync(string projectName, IProgress<string>? progress = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> StartProjectAsync(string projectName, IProgress<string>? progress = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> DeleteProjectAsync(string projectName, IProgress<string>? progress = null, CancellationToken ct = default);
    Task<IReadOnlyList<string>> RestartProjectAsync(string projectName, IProgress<string>? progress = null, CancellationToken ct = default);
    Task<IReadOnlyList<ComposeDeploymentResult>> RebuildProjectAsync(string projectName, string? registryMirror = null, IProgress<string>? progress = null, bool forcePull = false, CancellationToken ct = default);
    Task MigrateLegacyComposeProjectsAsync(CancellationToken ct = default);
}

public sealed class WslcComposeService : IWslcComposeService
{
    private const string LabelProject = "wslcc.compose.project";
    private const string LabelService = "wslcc.compose.service";
    private const string ComposeFolderName = "compose";
    private const string ComposeFileName = "docker-compose.yml";
    private const string DefaultProjectName = "compose";
    private const string ReservedProjectName = "wslcc-compose";
    private const char ProjectNameFiller = '_';
    private const string ContainerNotFoundCode = "WSLC_E_CONTAINER_NOT_FOUND";
    private const string ContainerNotRunningCode = "WSLC_E_CONTAINER_NOT_RUNNING";

    private readonly IWslcContainerService _containers;
    private readonly IWslcAuditService _audit;
    private readonly ComposeDeploymentRepository _deployments;
    private readonly IWslcSettingsService _settings;
    private readonly IWslcImageService _images;

    public WslcComposeService(
        IWslcContainerService containers, IWslcAuditService audit, ComposeDeploymentRepository deployments,
        IWslcSettingsService settings, IWslcImageService images)
    {
        _containers = containers;
        _audit = audit;
        _deployments = deployments;
        _settings = settings;
        _images = images;
    }

    public async Task<ComposeProjectInfo> LoadProjectAsync(string composeFilePath, CancellationToken ct = default)
    {
        await LeaveCallerThread();
        var services = ParseFile(composeFilePath, out var projectName);
        return new ComposeProjectInfo(projectName, composeFilePath, services);
    }

    public async Task MigrateLegacyComposeProjectsAsync(CancellationToken ct = default)
    {
        var legacy = WslcAppData.LegacyComposeDirectory();
        if (!Directory.Exists(legacy))
            return;

        var runningProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var containers = await _containers.ListAsync(ct: ct).ConfigureAwait(false);
            var entries = await _deployments.QueryAsync().ConfigureAwait(false);
            foreach (var group in entries.GroupBy(e => e.ProjectName, StringComparer.OrdinalIgnoreCase))
            {
                var hasRunning = group.Select(e => e.ContainerName)
                    .Intersect(containers.Where(c => c.State.Equals("running", StringComparison.OrdinalIgnoreCase)).Select(c => c.Name),
                        StringComparer.OrdinalIgnoreCase)
                    .Any();
                if (hasRunning)
                    runningProjects.Add(group.Key);
            }
        }
        catch
        {
        }

        foreach (var projDir in Directory.GetDirectories(legacy))
        {
            var name = Path.GetFileName(projDir);
            var target = Path.Combine(WslcAppData.ResolveDirectory(), ComposeFolderName, name);
            if (Directory.Exists(target) || runningProjects.Contains(name))
                continue;
            try
            {
                Directory.Move(projDir, target);
                var filePath = Path.Combine(target, ComposeFileName);
                if (File.Exists(filePath))
                    await SafeRecordAsync(() => _deployments.UpdateComposeFilePathAsync(name, filePath)).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    public async Task<IReadOnlyList<ComposeDeploymentResult>> DeployAsync(
        string composeFilePath, IProgress<string>? progress = null, string? registryMirror = null,
        bool forcePull = false, CancellationToken ct = default)
    {
        await LeaveCallerThread();
        if (!File.Exists(composeFilePath))
            throw new FileNotFoundException("Compose 文件不存在。", composeFilePath);

        var content = await File.ReadAllTextAsync(composeFilePath, ct).ConfigureAwait(false);
        var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(composeFilePath))!;
        progress?.Report($"解析 compose 文件（{Path.GetFileName(composeFilePath)}）...");
        var services = ParseContent(content, out var projectName, baseDirectory);
        var persistentPath = await PersistComposeFileAsync(projectName, content).ConfigureAwait(false);

        var ordered = TopologicalSort(services);
        progress?.Report($"共 {ordered.Count} 个服务，开始部署...");
        return await DeployServicesAsync(
            ordered, projectName, persistentPath, baseDirectory, progress, registryMirror, forcePull, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ComposeDeploymentResult>> DeployFromContentAsync(
        string content, string? composeFilePath, string? overrideProjectName = null, IProgress<string>? progress = null,
        string? registryMirror = null, bool forcePull = false, CancellationToken ct = default)
    {
        await LeaveCallerThread();
        if (string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("Compose 内容为空。");

        var originalDirectory = !string.IsNullOrEmpty(composeFilePath) && File.Exists(composeFilePath)
            ? Path.GetDirectoryName(Path.GetFullPath(composeFilePath))!
            : null;
        progress?.Report("解析 compose 内容...");
        var services = ParseContent(content, out var projectName, originalDirectory ?? Path.GetTempPath());
        if (!string.IsNullOrWhiteSpace(overrideProjectName))
            projectName = SanitizeProjectName(overrideProjectName.Trim());
        composeFilePath = await PersistComposeFileAsync(projectName, content).ConfigureAwait(false);

        var ordered = TopologicalSort(services);
        progress?.Report($"项目「{projectName}」共 {ordered.Count} 个服务，开始部署...");
        return await DeployServicesAsync(
            ordered, projectName, composeFilePath, originalDirectory, progress, registryMirror, forcePull, ct).ConfigureAwait(false);
    }

    /// <param name="originalDirectory">The folder of the file the user deployed; null for pasted content.</param>
    private async Task<IReadOnlyList<ComposeDeploymentResult>> DeployServicesAsync(
        IReadOnlyList<ComposeServiceDefinition> ordered, string projectName, string composeFilePath, string? originalDirectory,
        IProgress<string>? progress, string? registryMirror, bool forcePull, CancellationToken ct)
    {
        var baseDirectory = VolumeBaseDirectory(originalDirectory, composeFilePath);
        var localImages = await ListLocalImagesAsync(forcePull, ct).ConfigureAwait(false);
        var results = new List<ComposeDeploymentResult>();
        var index = 0;
        foreach (var service in ordered)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            progress?.Report($"[{index}/{ordered.Count}] 部署 {service.ContainerName}（{ApplyMirror(service.Image, registryMirror)}）...");
            var started = DateTimeOffset.Now;
            try
            {
                var options = ToCreateOptions(service, baseDirectory, projectName, registryMirror, forcePull, localImages);
                await _containers.RunAsync(options, progress, ct).ConfigureAwait(false);
                await SafeRecordAsync(() => _deployments.AddAsync(projectName, service.Name, service.ContainerName, composeFilePath, originalDirectory)).ConfigureAwait(false);
                await SafeRecordAsync(() => _audit.RecordAsync("compose", "deploy", $"{projectName}/{service.Name}", true, durationMs: ElapsedMs(started))).ConfigureAwait(false);
                var restartNote = IsUnsupportedRestartPolicy(service.Restart)
                    ? $"（restart 策略 '{service.Restart}' 在 wslc 3.0.5 不受支持，仅接受 always/no，未应用）"
                    : string.Empty;
                results.Add(new ComposeDeploymentResult(service.Name, service.ContainerName, true, restartNote));
                progress?.Report($"[{index}/{ordered.Count}] 已部署 {service.ContainerName} {restartNote}".Trim());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SafeRecordAsync(() => _audit.RecordAsync("compose", "deploy", $"{projectName}/{service.Name}", false, ex.Message, ElapsedMs(started))).ConfigureAwait(false);
                results.Add(new ComposeDeploymentResult(service.Name, service.ContainerName, false, ex.Message));
                progress?.Report($"[{index}/{ordered.Count}] 部署 {service.ContainerName} 失败：{ex.Message}");
            }
        }
        var ok = results.Count(r => r.Success);
        progress?.Report($"部署结束：成功 {ok}，失败 {results.Count - ok}，共 {results.Count}。");
        return results;
    }

    // Relative volume paths start at the folder of the file the user deployed. Pasted content has no
    // such folder and uses the one of the stored copy. A deploy and a rebuild must agree on this.
    private static string VolumeBaseDirectory(string? originalDirectory, string composeFilePath)
        => originalDirectory ?? Path.GetDirectoryName(Path.GetFullPath(composeFilePath))!;

    private async Task<string> PersistComposeFileAsync(string projectName, string content)
    {
        projectName = SanitizeProjectName(projectName);
        var baseDir = await ResolveComposeBaseDirectoryAsync().ConfigureAwait(false);
        var dir = Path.Combine(baseDir, projectName);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ComposeFileName);
        // No cancellation token: a write stopped halfway would leave a cut copy for the next rebuild.
        await File.WriteAllTextAsync(path, content).ConfigureAwait(false);
        return path;
    }

    private async Task<string> ResolveComposeBaseDirectoryAsync()
    {
        try
        {
            var configured = await _settings.GetComposeDirectoryAsync().ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                Directory.CreateDirectory(configured);
                return configured;
            }
        }
        catch
        {
        }
        return Path.Combine(WslcAppData.ResolveDirectory(), ComposeFolderName);
    }

    // The name is also a folder name and a label value. A character outside the allowed set is
    // replaced, not refused: a folder named "My Project" deploys without a "name:" in the file.
    internal static string SanitizeProjectName(string projectName)
    {
        var name = (projectName ?? string.Empty).Trim();
        if (name.Length == 0) return DefaultProjectName;
        return string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : ProjectNameFiller));
    }

    public async Task<IReadOnlyList<ComposeDeploymentResult>> RebuildProjectAsync(
        string projectName, string? registryMirror = null, IProgress<string>? progress = null,
        bool forcePull = false, CancellationToken ct = default)
    {
        await LeaveCallerThread();
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var results = new List<ComposeDeploymentResult>();
        progress?.Report($"共 {entries.Count} 个服务，开始重建...");

        var files = new Dictionary<string, (IReadOnlyList<ComposeServiceDefinition> Services, string? Error)>(StringComparer.OrdinalIgnoreCase);
        var localImages = await ListLocalImagesAsync(forcePull, ct).ConfigureAwait(false);
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            if (string.IsNullOrEmpty(entry.ComposeFilePath) || !File.Exists(entry.ComposeFilePath))
            {
                results.Add(new ComposeDeploymentResult(entry.ServiceName, entry.ContainerName, false, "compose 文件缺失，无法重建"));
                progress?.Report($"[{index}/{entries.Count}] 跳过 {entry.ContainerName}：compose 文件缺失");
                continue;
            }

            // The file is read before the container is removed, and once for all its services: a file
            // that cannot be used leaves the container as it is.
            if (!files.TryGetValue(entry.ComposeFilePath, out var file))
                files[entry.ComposeFilePath] = file = TryParseFile(entry.ComposeFilePath);
            var services = file.Services;
            var service = services.FirstOrDefault(s => s.Name == entry.ServiceName && s.ContainerName == entry.ContainerName)
                ?? services.FirstOrDefault(s => s.Name == entry.ServiceName)
                ?? services.FirstOrDefault(s => s.ContainerName == entry.ContainerName);
            if (service is null)
            {
                var reason = file.Error ?? "compose 文件中找不到该服务";
                results.Add(new ComposeDeploymentResult(entry.ServiceName, entry.ContainerName, false, reason));
                progress?.Report($"[{index}/{entries.Count}] 重建 {entry.ContainerName} 失败：{reason}");
                continue;
            }

            progress?.Report($"[{index}/{entries.Count}] 强制重建 {entry.ContainerName} ...");
            await StopAndRemoveAsync(entry.ContainerName, ct).ConfigureAwait(false);

            var directory = VolumeBaseDirectory(entry.BaseDirectory, entry.ComposeFilePath);
            var started = DateTimeOffset.Now;
            try
            {
                var options = ToCreateOptions(service, directory, projectName, registryMirror, forcePull, localImages);
                await _containers.RunAsync(options, progress, ct).ConfigureAwait(false);
                await SafeRecordAsync(() => _audit.RecordAsync("compose", "rebuild", $"{projectName}/{service.Name}", true, durationMs: ElapsedMs(started))).ConfigureAwait(false);
                results.Add(new ComposeDeploymentResult(service.Name, service.ContainerName, true, null));
                progress?.Report($"[{index}/{entries.Count}] 已重建 {entry.ContainerName}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await SafeRecordAsync(() => _audit.RecordAsync("compose", "rebuild", $"{projectName}/{service.Name}", false, ex.Message, ElapsedMs(started))).ConfigureAwait(false);
                results.Add(new ComposeDeploymentResult(service.Name, entry.ContainerName, false, ex.Message));
                progress?.Report($"[{index}/{entries.Count}] 重建 {entry.ContainerName} 失败：{ex.Message}");
            }
        }
        return results;
    }

    public async Task<IReadOnlyList<string>> StopAsync(
        string composeFilePath, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        await LeaveCallerThread();
        var services = ParseFile(composeFilePath, out var projectName);
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var targets = entries.Count > 0
            ? entries.Select(e => e.ContainerName).ToList()
            : services.Select(s => s.ContainerName).ToList();
        var stopped = new List<string>();
        foreach (var name in targets)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"下线 {name} ...");
            stopped.AddRange(await StopContainerAsync(name, progress, ct).ConfigureAwait(false));
        }
        return stopped;
    }

    public async Task<IReadOnlyList<ComposeProjectStatus>> ListProjectsAsync(CancellationToken ct = default)
    {
        var projectNames = await _deployments.GetProjectNamesAsync().ConfigureAwait(false);
        if (projectNames.Count == 0) return Array.Empty<ComposeProjectStatus>();

        var containers = await _containers.ListAsync().ConfigureAwait(false);
        var byName = containers.ToDictionary(c => c.Name, c => c, StringComparer.OrdinalIgnoreCase);

        var allEntries = await _deployments.QueryAsync().ConfigureAwait(false);
        var projects = new List<ComposeProjectStatus>();
        foreach (var project in projectNames)
        {
            var entries = allEntries.Where(e => e.ProjectName == project).ToList();
            var services = entries.Select(e =>
            {
                var container = byName.TryGetValue(e.ContainerName, out var c) ? c : null;
                return new ComposeServiceStatus(
                    e.ServiceName,
                    e.ContainerName,
                    container?.Image ?? "-",
                    container?.State ?? "missing",
                    container?.Status ?? "容器不存在（已被手动删除）",
                    container?.State.Equals("running", StringComparison.OrdinalIgnoreCase) == true);
            }).ToList();
            var filePath = entries.Select(e => e.ComposeFilePath).FirstOrDefault(f => !string.IsNullOrEmpty(f));
            projects.Add(new ComposeProjectStatus(project, filePath, services));
        }
        return projects;
    }

    public async Task<IReadOnlyList<string>> StopProjectAsync(
        string projectName, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var stopped = new List<string>();
        progress?.Report($"共 {entries.Count} 个服务，开始停止...");
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            progress?.Report($"[{index}/{entries.Count}] 停止 {entry.ContainerName} ...");
            try
            {
                await _containers.StopAsync(entry.ContainerName, ct).ConfigureAwait(false);
                stopped.Add(entry.ContainerName);
                progress?.Report($"[{index}/{entries.Count}] 已停止 {entry.ContainerName}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsContainerMissing(ex))
                {
                    stopped.Add(entry.ContainerName);
                    progress?.Report($"[{index}/{entries.Count}] 已停止 {entry.ContainerName}（容器不存在/未运行）");
                }
                else
                {
                    progress?.Report($"[{index}/{entries.Count}] 停止 {entry.ContainerName} 失败：{ex.Message}");
                }
            }
        }
        return stopped;
    }

    public async Task<IReadOnlyList<string>> DeleteProjectAsync(
        string projectName, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var deleted = new List<string>();
        progress?.Report($"共 {entries.Count} 个服务，开始删除...");
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            progress?.Report($"[{index}/{entries.Count}] 删除 {entry.ContainerName} ...");
            var (gone, failure) = await StopAndRemoveAsync(entry.ContainerName, ct).ConfigureAwait(false);
            if (gone)
            {
                await _deployments.RemoveAsync(entry.ContainerName).ConfigureAwait(false);
                deleted.Add(entry.ContainerName);
                progress?.Report(failure is null
                    ? $"[{index}/{entries.Count}] 已删除 {entry.ContainerName}"
                    : $"[{index}/{entries.Count}] 已删除 {entry.ContainerName}（容器不存在）");
            }
            else
            {
                progress?.Report($"[{index}/{entries.Count}] 删除 {entry.ContainerName} 失败：{failure?.Message}");
            }
        }
        return deleted;
    }

    public async Task<IReadOnlyList<string>> StartProjectAsync(
        string projectName, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var started = new List<string>();
        progress?.Report($"共 {entries.Count} 个服务，开始启动...");
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            progress?.Report($"[{index}/{entries.Count}] 启动 {entry.ContainerName} ...");
            try
            {
                await _containers.StartAsync(entry.ContainerName, ct).ConfigureAwait(false);
                started.Add(entry.ContainerName);
                progress?.Report($"[{index}/{entries.Count}] 已启动 {entry.ContainerName}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (IsContainerMissing(ex))
                {
                    progress?.Report($"[{index}/{entries.Count}] 跳过 {entry.ContainerName}（容器不存在）");
                }
                else
                {
                    progress?.Report($"[{index}/{entries.Count}] 启动 {entry.ContainerName} 失败：{ex.Message}");
                }
            }
        }
        return started;
    }

    public async Task<IReadOnlyList<string>> RestartProjectAsync(
        string projectName, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var entries = await ProjectEntriesAsync(projectName).ConfigureAwait(false);
        var restarted = new List<string>();
        progress?.Report($"共 {entries.Count} 个服务，开始重启...");
        var index = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            progress?.Report($"[{index}/{entries.Count}] 重启 {entry.ContainerName} ...");
            try
            {
                await _containers.RestartAsync(entry.ContainerName, ct).ConfigureAwait(false);
                restarted.Add(entry.ContainerName);
                progress?.Report($"[{index}/{entries.Count}] 已重启 {entry.ContainerName}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException && IsContainerMissing(ex))
            {
                progress?.Report($"[{index}/{entries.Count}] {entry.ContainerName} 未运行，改为启动 ...");
                try
                {
                    await _containers.StartAsync(entry.ContainerName, ct).ConfigureAwait(false);
                    restarted.Add(entry.ContainerName);
                    progress?.Report($"[{index}/{entries.Count}] 已启动 {entry.ContainerName}");
                }
                catch (Exception ex2) when (ex2 is not OperationCanceledException)
                {
                    if (IsContainerMissing(ex2))
                    {
                        progress?.Report($"[{index}/{entries.Count}] 跳过 {entry.ContainerName}（容器不存在）");
                    }
                    else
                    {
                        progress?.Report($"[{index}/{entries.Count}] 启动 {entry.ContainerName} 失败：{ex2.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                progress?.Report($"[{index}/{entries.Count}] 重启 {entry.ContainerName} 失败：{ex.Message}");
            }
        }
        return restarted;
    }

    private async Task<IReadOnlyList<ComposeDeploymentEntry>> ProjectEntriesAsync(string projectName)
        => (await _deployments.QueryAsync().ConfigureAwait(false))
            .Where(e => e.ProjectName == projectName)
            .ToList();

    // wslc translates the message to the display language of Windows; the error code is the same in all of them.
    internal static bool IsContainerMissing(Exception ex)
        => ex is WslcCliException { WslcErrorCode: ContainerNotFoundCode or ContainerNotRunningCode };

    private async Task<IReadOnlyList<string>> StopContainerAsync(string name, IProgress<string>? progress, CancellationToken ct)
    {
        var (gone, failure) = await StopAndRemoveAsync(name, ct).ConfigureAwait(false);
        if (gone)
            await _deployments.RemoveAsync(name).ConfigureAwait(false);
        if (failure is null)
        {
            progress?.Report($"已删除 {name}");
            await SafeRecordAsync(() => _audit.RecordAsync("compose", "down", name, true)).ConfigureAwait(false);
            return new[] { name };
        }
        progress?.Report($"删除 {name} 失败：{failure.Message}");
        await SafeRecordAsync(() => _audit.RecordAsync("compose", "down", name, false, failure.Message)).ConfigureAwait(false);
        return Array.Empty<string>();
    }

    /// <summary>
    /// Stops the container and removes it by force. <c>Gone</c>: the container no longer exists, so its
    /// record may go too. <c>Failure</c>: what the removal reported, also when the container was not there.
    /// </summary>
    private async Task<(bool Gone, Exception? Failure)> StopAndRemoveAsync(string name, CancellationToken ct)
    {
        try
        {
            await _containers.StopAsync(name, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
        }
        try
        {
            await _containers.RemoveAsync(name, force: true, ct).ConfigureAwait(false);
            return (true, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (IsContainerMissing(ex), ex);
        }
    }

    private (IReadOnlyList<ComposeServiceDefinition> Services, string? Error) TryParseFile(string composeFilePath)
    {
        try
        {
            return (ParseFile(composeFilePath, out _), null);
        }
        catch (Exception ex)
        {
            return (Array.Empty<ComposeServiceDefinition>(), ex.Message);
        }
    }

    private IReadOnlyList<ComposeServiceDefinition> ParseContent(string content, out string projectName, string baseDirectory)
    {
        var yaml = new YamlStream();
        using var reader = new StringReader(content);
        yaml.Load(reader);

        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
            throw new InvalidDataException("Compose 内容格式无效。");

        var services = ParseServices(root);
        projectName = ResolveProjectName(GetScalar(root, "name"), baseDirectory, services.Count > 0 ? services[0].Name : null);

        return services;
    }

    // One rule for every path. A stop by file finds the records of a deploy only when both compute the same name.
    internal static string ResolveProjectName(string? declaredName, string baseDirectory, string? firstService)
    {
        var directoryName = Path.GetFileName(baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var inTemp = baseDirectory.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);
        var projectName = declaredName
            ?? (inTemp && firstService is not null ? $"{firstService}-compose" : directoryName);
        if (string.IsNullOrEmpty(projectName) || projectName.Equals(ReservedProjectName, StringComparison.OrdinalIgnoreCase))
            projectName = DefaultProjectName;
        return SanitizeProjectName(projectName);
    }

    private IReadOnlyList<ComposeServiceDefinition> ParseFile(string composeFilePath, out string projectName)
    {
        if (!File.Exists(composeFilePath))
            throw new FileNotFoundException("Compose 文件不存在。", composeFilePath);

        return ParseContent(
            File.ReadAllText(composeFilePath), out projectName, Path.GetDirectoryName(Path.GetFullPath(composeFilePath))!);
    }

    private static IReadOnlyList<ComposeServiceDefinition> ParseServices(YamlMappingNode root)
    {
        if (!root.Children.TryGetValue(new YamlScalarNode("services"), out var servicesNode)
            || servicesNode is not YamlMappingNode services)
            throw new InvalidDataException("Compose 缺少 services 定义。");

        var result = new List<ComposeServiceDefinition>();
        foreach (var entry in services.Children)
        {
            if (entry.Key is not YamlScalarNode nameNode || entry.Value is not YamlMappingNode svc)
                continue;
            var name = nameNode.Value!;
            var image = GetScalar(svc, "image")
                ?? throw new InvalidDataException($"服务 {name} 缺少 image 定义。");
            var containerName = GetScalar(svc, "container_name") ?? name;
            var ports = GetStringList(svc, name, "ports");
            var environment = GetEnvironment(svc);
            var volumes = GetStringList(svc, name, "volumes");
            var dependsOn = GetStringList(svc, name, "depends_on", mappingKeys: true);
            var command = GetCommand(svc);
            var restart = GetScalar(svc, "restart");

            result.Add(new ComposeServiceDefinition(
                name, image, containerName, ports, environment, volumes, dependsOn, command, restart));
        }
        return result;
    }

    private static IReadOnlyList<ComposeServiceDefinition> TopologicalSort(IReadOnlyList<ComposeServiceDefinition> services)
    {
        var byName = new Dictionary<string, ComposeServiceDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var service in services)
        {
            byName.TryAdd(service.ContainerName, service);
            byName.TryAdd(service.Name, service);
        }
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ComposeServiceDefinition>();

        void Visit(ComposeServiceDefinition service)
        {
            if (visited.Contains(service.ContainerName)) return;
            if (!visiting.Add(service.ContainerName))
                throw new InvalidDataException($"服务依赖存在循环：{service.ContainerName}。");
            foreach (var dep in service.DependsOn)
            {
                if (byName.TryGetValue(dep, out var depService))
                    Visit(depService);
            }
            visiting.Remove(service.ContainerName);
            visited.Add(service.ContainerName);
            ordered.Add(service);
        }

        foreach (var service in services)
            Visit(service);

        return ordered;
    }

    private static ContainerCreateOptions ToCreateOptions(
        ComposeServiceDefinition service, string baseDirectory, string projectName, string? registryMirror,
        bool forcePull, IReadOnlySet<string> localImages)
    {
        var volumes = new List<string>();
        foreach (var volume in service.Volumes)
        {
            var parts = volume.Split(':');
            if (parts.Length >= 2 && parts[0].StartsWith(".", StringComparison.Ordinal))
            {
                var source = Path.GetFullPath(Path.Combine(baseDirectory, parts[0]));
                var container = parts[1];
                var mode = parts.Length > 2 ? $":{parts[2]}" : string.Empty;
                volumes.Add($"{source}:{container}{mode}");
            }
            else
            {
                volumes.Add(volume);
            }
        }

        var resolvedImage = ResolveImage(service.Image, registryMirror, localImages);

        return new ContainerCreateOptions(
            service.ContainerName,
            resolvedImage,
            service.Ports,
            service.Environment,
            volumes,
            AutoRemove: false,
            Detached: true,
            Command: service.Command,
            Labels: new Dictionary<string, string>
            {
                [LabelProject] = projectName,
                [LabelService] = service.Name,
            },
            PullPolicy: forcePull ? "always" : "missing",
            Restart: NormalizeRestartPolicy(service.Restart));
    }

    private static string? NormalizeRestartPolicy(string? restart)
    {
        if (string.IsNullOrWhiteSpace(restart)) return null;
        var value = restart.Trim().ToLowerInvariant();
        return value is "always" or "no" ? value : null;
    }

    private static bool IsUnsupportedRestartPolicy(string? restart)
        => !string.IsNullOrWhiteSpace(restart) && NormalizeRestartPolicy(restart) is null;

    /// <summary>
    /// 解析镜像引用：本地已有且未强制拉取时直接用原名（避免被加速源拼成不存在的仓库）；
    /// 否则叠加加速源并用 --pull 策略拉取。
    /// </summary>
    private static string ResolveImage(string image, string? registryMirror, IReadOnlySet<string> localImages)
        => localImages.Contains(NormalizeImageRef(image)) ? image : ApplyMirror(image, registryMirror);

    // One listing serves every service of a deploy or of a rebuild. A forced pull takes no image as local.
    private async Task<IReadOnlySet<string>> ListLocalImagesAsync(bool forcePull, CancellationToken ct)
    {
        var local = new HashSet<string>(StringComparer.Ordinal);
        if (forcePull) return local;
        try
        {
            var images = await _images.ListAsync(ct: ct).ConfigureAwait(false);
            foreach (var item in images)
            {
                local.Add(NormalizeImageRef(item.FullName));
                local.Add(NormalizeImageRef(item.Repository));
            }
        }
        catch
        {
        }
        return local;
    }

    private static string NormalizeImageRef(string value)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.StartsWith("docker.io/", StringComparison.OrdinalIgnoreCase)) v = v[10..];
        if (v.StartsWith("index.docker.io/", StringComparison.OrdinalIgnoreCase)) v = v[16..];
        if (v.StartsWith("library/", StringComparison.OrdinalIgnoreCase)) v = v[8..];
        if (!v.Contains(':') || v.LastIndexOf('/') > v.LastIndexOf(':'))
            v += ":latest";
        return v;
    }

    internal static string ApplyMirror(string image, string? registryMirror)
    {
        if (string.IsNullOrEmpty(registryMirror)) return image;
        // Only the text before a slash can name a registry. There a colon is its port (host:5000/app);
        // without a slash the colon starts the tag (nginx:1.27).
        var slash = image.IndexOf('/');
        var registry = slash < 0 ? string.Empty : image[..slash];
        var hasRegistry = registry.Contains('.', StringComparison.Ordinal)
            || registry.Contains(':')
            || registry == "localhost"
            || registry is "docker.io" or "index.docker.io";
        if (hasRegistry) return image;
        return $"{registryMirror.TrimEnd('/')}/{image}";
    }

    // The callers are on the UI thread. After this await the method runs on the thread pool, so the YAML
    // is parsed and the files and the database are read and written away from the thread of the caller.
    private static ConfiguredTaskAwaitable LeaveCallerThread()
        => Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

    private static string? GetScalar(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var node)) return null;
        return node is YamlScalarNode scalar ? scalar.Value : null;
    }

    /// <param name="mappingKeys">True for a key that also has a mapping form whose keys are the values (depends_on).</param>
    private static IReadOnlyList<string> GetStringList(YamlMappingNode map, string serviceName, string key, bool mappingKeys = false)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var node)) return Array.Empty<string>();
        if (node is YamlScalarNode scalar)
            return string.IsNullOrEmpty(scalar.Value) ? Array.Empty<string>() : new[] { scalar.Value! };
        IEnumerable<YamlNode> items = node switch
        {
            YamlSequenceNode sequence => sequence.Children,
            YamlMappingNode mapping when mappingKeys => mapping.Children.Keys,
            _ => throw UnsupportedForm(serviceName, key),
        };
        var list = new List<string>();
        foreach (var item in items)
        {
            // A mapping here is the long syntax (target and published, type and source). Skipping it would
            // start the container without that port or volume, so the file is refused.
            if (item is not YamlScalarNode s) throw UnsupportedForm(serviceName, key);
            if (!string.IsNullOrEmpty(s.Value)) list.Add(s.Value!);
        }
        return list;
    }

    private static InvalidDataException UnsupportedForm(string serviceName, string key)
        => new($"Service '{serviceName}': '{key}' must be a list of plain strings. The long (mapping) syntax is not supported.");

    private static IReadOnlyList<string> GetEnvironment(YamlMappingNode svc)
    {
        if (!svc.Children.TryGetValue(new YamlScalarNode("environment"), out var node)) return Array.Empty<string>();
        var result = new List<string>();
        if (node is YamlSequenceNode sequence)
        {
            foreach (var item in sequence.Children)
            {
                if (item is YamlScalarNode s && !string.IsNullOrEmpty(s.Value))
                    result.Add(s.Value!);
            }
        }
        else if (node is YamlMappingNode mapping)
        {
            foreach (var pair in mapping.Children)
            {
                if (pair.Key is YamlScalarNode k)
                    result.Add(pair.Value is YamlScalarNode v ? $"{k.Value}={v.Value}" : $"{k.Value}");
            }
        }
        return result;
    }

    private static IReadOnlyList<string>? GetCommand(YamlMappingNode svc)
    {
        if (!svc.Children.TryGetValue(new YamlScalarNode("command"), out var node)) return null;
        if (node is YamlScalarNode scalar && !string.IsNullOrEmpty(scalar.Value))
            return CommandLine.Split(scalar.Value);
        if (node is YamlSequenceNode sequence)
        {
            var list = new List<string>();
            foreach (var item in sequence.Children)
            {
                if (item is YamlScalarNode s && !string.IsNullOrEmpty(s.Value))
                    list.Add(s.Value!);
            }
            return list;
        }
        return null;
    }
}