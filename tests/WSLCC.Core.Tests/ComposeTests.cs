using Microsoft.Data.Sqlite;
using WSLCC.Core;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC.Data;

// The container and image services are replaced by the classes below, so no test calls wslc. The files and
// the database are created in a folder of their own below the temp folder.
internal static class ComposeTests
{
    private const string Mirror = "mirror.example";
    private const string MissingContainer = "WSLC_E_CONTAINER_NOT_FOUND";

    private const string TwoServices = """
        name: demo
        services:
          web:
            image: web:1
            volumes:
              - ./site:/srv:ro
            depends_on:
              db:
                condition: service_started
          db:
            image: db:1
        """;

    private const string ThreeServices = """
        name: demo
        services:
          a:
            image: a:1
          b:
            image: b:1
          c:
            image: c:1
        """;

    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("compose: the mirror goes only before an image without a registry", MirrorSkipsImagesWithRegistry),
        ("compose: a command line is split at spaces outside quotes", SplitsCommandLine),
        ("compose: the project name follows the file, its folder or the first service", ResolvesProjectName),
        ("compose: only the error code says that a container is missing", MissingContainerIsKnownByCode),
        ("compose: the long syntax of a port is refused, not skipped", LongPortSyntaxIsRefused),
        ("compose: a deploy follows depends_on written as a mapping", DeployFollowsDependsOnMapping),
        ("compose: a rebuild mounts the same folder as the deploy", RebuildMountsTheSameFolder),
        ("compose: a file that no longer parses keeps the container", BrokenFileKeepsTheContainer),
        ("compose: deleting keeps the record of a container that was not removed", DeleteKeepsRecordOfFailure),
        ("compose: a database without base_directory opens and records a deploy", OldDatabaseGetsTheColumn),
        ("compose: starting a project says what happened to each container", StartSaysWhatHappenedToEach),
        ("compose: a restart starts a container that is gone, with the lines of a start", RestartStartsWhatIsGone),
        ("compose: a cancelled start ends the project at that container", CancelledStartEndsTheProject),
        ("compose: a start that worked is not a failed start when its line cannot be given", StartedIsNotAFailedStart),
    ];

    private static void MirrorSkipsImagesWithRegistry()
    {
        foreach (var image in new[] { "nginx", "library/nginx", "nginx:1.27", "usuario/app:1.0" })
            Check.Equal($"{Mirror}/{image}", WslcComposeService.ApplyMirror(image, Mirror + "/"), image);
        foreach (var image in new[] { "ghcr.io/a/b", "localhost/app", "meuhost:5000/app", "docker.io/library/nginx" })
            Check.Equal(image, WslcComposeService.ApplyMirror(image, Mirror), image);
        Check.Equal("nginx", WslcComposeService.ApplyMirror("nginx", null), "no mirror");
    }

    private static void SplitsCommandLine()
    {
        Check.Equal("sh|-c|echo \"a b\"", Join(CommandLine.Split("sh -c 'echo \"a b\"'")), "one kind of quote inside the other");
        Check.Equal("--name=my app|x", Join(CommandLine.Split("  --name=\"my app\"\t x ")), "a quote in the middle of a word");
        Check.True(CommandLine.Split("  ") is null, "a blank text has no arguments");
        Check.Equal("a b|c\"d|e\\f|$x|\\n", Join(CommandLine.Split("""a\ b "c\"d" 'e\f' "\$x" "\n" """)), "a backslash outside and inside quotes");
        Check.Equal("x||y", Join(CommandLine.Split("x \"\" y")), "an argument with no text");
        Check.Equal("run|--fast|on", Join(CommandLine.Split("run \\\n  --fast \\\r\n o\\\nn")), "a line that goes on in the next one");
        foreach (var open in new[] { "sh -c 'echo", "echo \"a b" })
        {
            var refused = false;
            try { CommandLine.Split(open); }
            catch (InvalidDataException) { refused = true; }
            Check.True(refused, $"a quote that is not closed is refused: {open}");
        }
    }

    private static void ResolvesProjectName()
    {
        const string folder = @"D:\work\My Project";
        Check.Equal("shop", WslcComposeService.ResolveProjectName("shop", folder, "web"), "name in the file");
        Check.Equal("My_Project", WslcComposeService.ResolveProjectName(null, folder, "web"), "name of the folder");
        Check.Equal("My_Project", WslcComposeService.ResolveProjectName(null, folder + @"\", "web"), "folder with a final separator");
        Check.Equal("web-compose", WslcComposeService.ResolveProjectName(null, Path.GetTempPath(), "web"), "pasted content");
        Check.Equal("compose", WslcComposeService.ResolveProjectName("wslcc-compose", folder, "web"), "reserved name");
        Check.Equal("___x", WslcComposeService.SanitizeProjectName("../x"), "no separator or dot survives");
    }

    private static void MissingContainerIsKnownByCode()
    {
        Check.True(WslcComposeService.IsContainerMissing(new WslcCliException("qualquer texto", MissingContainer)), "code of a missing container");
        Check.True(!WslcComposeService.IsContainerMissing(new WslcCliException("container not found")), "text without a code");
    }

    private static void LongPortSyntaxIsRefused()
    {
        using var ws = new Workspace();
        var file = ws.Compose("services:\n  web:\n    image: web:1\n    ports:\n      - target: 80\n        published: 8080\n");
        try
        {
            ws.Service.LoadProjectAsync(file).GetAwaiter().GetResult();
        }
        catch (InvalidDataException ex)
        {
            Check.True(ex.Message.Contains("'web'") && ex.Message.Contains("'ports'"), $"the message names the place: {ex.Message}");
            return;
        }
        throw new InvalidOperationException("the file was accepted");
    }

    private static void DeployFollowsDependsOnMapping()
    {
        using var ws = new Workspace();
        ws.Deploy(TwoServices);
        Check.Equal("db|web", Join(ws.Containers.Created.Select(o => o.Name)), "order of creation");
    }

    private static void RebuildMountsTheSameFolder()
    {
        using var ws = new Workspace();
        ws.Deploy(TwoServices);
        var expected = $"{Path.Combine(ws.ProjectFolder, "site")}:/srv:ro";
        Check.Equal(expected, ws.VolumesOf("web"), "volume of the deploy");

        ws.Containers.Created.Clear();
        ws.Service.RebuildProjectAsync("demo").GetAwaiter().GetResult();
        Check.Equal(2, ws.Containers.Created.Count, "containers created by the rebuild");
        Check.Equal(expected, ws.VolumesOf("web"), "volume of the rebuild");
    }

    private static void BrokenFileKeepsTheContainer()
    {
        using var ws = new Workspace();
        ws.Deploy(TwoServices);
        File.WriteAllText(ws.Records()[0].ComposeFilePath!, "services: [");

        var results = ws.Service.RebuildProjectAsync("demo").GetAwaiter().GetResult();
        Check.True(results.Count == 2 && results.All(r => !r.Success), "both services report a failure");
        Check.Equal(0, ws.Containers.Removed.Count, "containers removed");
    }

    private static void DeleteKeepsRecordOfFailure()
    {
        using var ws = new Workspace();
        ws.Deploy(TwoServices);
        ws.Containers.RemoveErrors["web"] = new WslcCliException("in use");
        ws.Containers.RemoveErrors["db"] = new WslcCliException("gone", MissingContainer);

        var deleted = ws.Service.DeleteProjectAsync("demo").GetAwaiter().GetResult();
        Check.Equal("db", Join(deleted), "deleted containers");
        Check.Equal("web", Join(ws.Records().Select(e => e.ContainerName)), "records that stay");
    }

    private static void OldDatabaseGetsTheColumn()
    {
        using var ws = new Workspace(oldDatabase: true);
        var old = ws.Records().Single();
        Check.Equal("old", old.ContainerName, "record of the older version");
        Check.True(old.BaseDirectory is null, "an old record has no base directory");

        ws.Deploy(TwoServices);
        Check.Equal(ws.ProjectFolder, ws.Records().Single(e => e.ContainerName == "web").BaseDirectory, "base directory of a new record");
    }

    private static void StartSaysWhatHappenedToEach()
    {
        using var ws = new Workspace();
        ws.Deploy(ThreeServices);
        var failure = FailStartOfBAndC(ws);
        var lines = new Lines();

        var started = ws.Service.StartProjectAsync("demo", lines).GetAwaiter().GetResult();

        Check.Equal("a", Join(started), "started containers");
        Check.Equal(
            Join([
                CoreText.Get("Compose.StartStart", 3),
                CoreText.Get("Compose.Starting", 1, 3, "a"),
                CoreText.Get("Compose.Started", 1, 3, "a"),
                CoreText.Get("Compose.Starting", 2, 3, "b"),
                CoreText.Get("Compose.SkippedNotFound", 2, 3, "b"),
                CoreText.Get("Compose.Starting", 3, 3, "c"),
                CoreText.Get("Compose.StartFailed", 3, 3, "c", failure.Message),
            ]),
            Join(lines.Seen), "lines of the start");
    }

    private static void RestartStartsWhatIsGone()
    {
        using var ws = new Workspace();
        ws.Deploy(ThreeServices);
        var failure = FailStartOfBAndC(ws);
        foreach (var name in new[] { "a", "b", "c" })
            ws.Containers.RestartErrors[name] = new WslcCliException("gone", MissingContainer);
        var lines = new Lines();

        var restarted = ws.Service.RestartProjectAsync("demo", lines).GetAwaiter().GetResult();

        Check.Equal("a", Join(restarted), "restarted containers");
        Check.Equal(
            Join([
                CoreText.Get("Compose.RestartStart", 3),
                CoreText.Get("Compose.Restarting", 1, 3, "a"),
                CoreText.Get("Compose.NotRunningStarting", 1, 3, "a"),
                CoreText.Get("Compose.Started", 1, 3, "a"),
                CoreText.Get("Compose.Restarting", 2, 3, "b"),
                CoreText.Get("Compose.NotRunningStarting", 2, 3, "b"),
                CoreText.Get("Compose.SkippedNotFound", 2, 3, "b"),
                CoreText.Get("Compose.Restarting", 3, 3, "c"),
                CoreText.Get("Compose.NotRunningStarting", 3, 3, "c"),
                CoreText.Get("Compose.StartFailed", 3, 3, "c", failure.Message),
            ]),
            Join(lines.Seen), "lines of the restart");
    }

    private static void CancelledStartEndsTheProject()
    {
        using var ws = new Workspace();
        ws.Deploy(ThreeServices);
        ws.Containers.StartErrors["a"] = new OperationCanceledException();
        ws.Containers.RestartErrors["a"] = new WslcCliException("gone", MissingContainer);

        var lines = new Lines();
        Check.True(IsCancelled(ws.Service.StartProjectAsync("demo", lines)), "the start ends as cancelled");
        Check.Equal(CoreText.Get("Compose.Starting", 1, 3, "a"), lines.Seen[^1], "last line of the start");

        lines = new Lines();
        Check.True(IsCancelled(ws.Service.RestartProjectAsync("demo", lines)), "the restart ends as cancelled");
        Check.Equal(CoreText.Get("Compose.NotRunningStarting", 1, 3, "a"), lines.Seen[^1], "last line of the restart");
    }

    private static void StartedIsNotAFailedStart()
    {
        using var ws = new Workspace();
        ws.Deploy(ThreeServices);
        var lines = new Lines { Refused = CoreText.Get("Compose.Started", 1, 3, "a") };

        var message = string.Empty;
        try { ws.Service.StartProjectAsync("demo", lines).GetAwaiter().GetResult(); }
        catch (InvalidOperationException ex) { message = ex.Message; }

        Check.Equal(lines.Refused, message, "the error of the caller reaches the caller");
        Check.Equal(CoreText.Get("Compose.Starting", 1, 3, "a"), lines.Seen[^1], "no line says that the container did not start");
    }

    // With a, which starts, these are the three results of starting one container: b is gone and c fails.
    private static WslcCliException FailStartOfBAndC(Workspace ws)
    {
        var failure = new WslcCliException("in use");
        ws.Containers.StartErrors["b"] = new WslcCliException("gone", MissingContainer);
        ws.Containers.StartErrors["c"] = failure;
        return failure;
    }

    private static bool IsCancelled(Task operation)
    {
        try { operation.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { return true; }
        return false;
    }

    private static string Join(IEnumerable<string>? parts) => string.Join('|', parts ?? []);

    // Progress<T> delivers later and on another thread; these tests read the order of the lines.
    private sealed class Lines : IProgress<string>
    {
        public List<string> Seen { get; } = [];

        // A line that the caller cannot take: its own error, with the line as the message.
        public string? Refused { get; init; }

        public void Report(string value)
        {
            if (value == Refused) throw new InvalidOperationException(value);
            Seen.Add(value);
        }
    }

    private sealed class Workspace : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "wslcc-compose-tests", Guid.NewGuid().ToString("N"));
        private readonly ComposeDeploymentRepository _records;

        public Workspace(bool oldDatabase = false)
        {
            Directory.CreateDirectory(ProjectFolder);
            var db = new WslcDatabase(Path.Combine(_folder, "test.db"));
            if (oldDatabase) CreateOldTable(db);
            db.InitializeAsync().GetAwaiter().GetResult();

            _records = new ComposeDeploymentRepository(db);
            var settings = new WslcSettingsService(
                new SettingsRepository(db), new WslcSettingsFileService(Path.Combine(_folder, WslcSettingsFileService.FileName)));
            settings.SetComposeDirectoryAsync(Path.Combine(_folder, "stored")).GetAwaiter().GetResult();
            Service = new WslcComposeService(
                Containers, new WslcAuditService(new AuditLogRepository(db)), _records, settings, new NoImages());
        }

        public string ProjectFolder => Path.Combine(_folder, "project");

        public FakeContainers Containers { get; } = new();

        public WslcComposeService Service { get; }

        public string Compose(string content)
        {
            var path = Path.Combine(ProjectFolder, "docker-compose.yml");
            File.WriteAllText(path, content);
            return path;
        }

        public void Deploy(string content)
        {
            var results = Service.DeployAsync(Compose(content)).GetAwaiter().GetResult();
            Check.True(results.All(r => r.Success), $"deploy: {Join(results.Select(r => r.Error ?? string.Empty))}");
        }

        public string VolumesOf(string container) => Join(Containers.Created.Single(o => o.Name == container).Volumes);

        public IReadOnlyList<ComposeDeploymentEntry> Records() => _records.QueryAsync().GetAwaiter().GetResult();

        // The table as the version before base_directory created it.
        private static void CreateOldTable(WslcDatabase db)
            => db.ExecuteWriteAsync(async conn =>
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE compose_deployment (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        project_name TEXT NOT NULL,
                        service_name TEXT NOT NULL,
                        container_name TEXT NOT NULL,
                        compose_file_path TEXT,
                        deployed_at TEXT NOT NULL
                    );
                    INSERT INTO compose_deployment (project_name, service_name, container_name, deployed_at)
                    VALUES ('before', 'old', 'old', '2026-01-02T03:04:05.0000000+00:00');
                    """;
                return await cmd.ExecuteNonQueryAsync();
            }).GetAwaiter().GetResult();

        public void Dispose()
        {
            // A pooled connection keeps the database file open.
            SqliteConnection.ClearAllPools();
            Directory.Delete(_folder, recursive: true);
        }
    }

    private sealed class FakeContainers : IWslcContainerService
    {
        public List<ContainerCreateOptions> Created { get; } = [];

        public List<string> Removed { get; } = [];

        public Dictionary<string, Exception> RemoveErrors { get; } = [];

        public Dictionary<string, Exception> StartErrors { get; } = [];

        public Dictionary<string, Exception> RestartErrors { get; } = [];

        public Task RunAsync(ContainerCreateOptions options, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            Created.Add(options);
            return Task.CompletedTask;
        }

        public Task StopAsync(string nameOrId, CancellationToken ct = default) => Task.CompletedTask;

        public Task RemoveAsync(string nameOrId, bool force = false, CancellationToken ct = default)
        {
            if (RemoveErrors.TryGetValue(nameOrId, out var error)) return Task.FromException(error);
            Removed.Add(nameOrId);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<ContainerItem>> ListAsync(bool includeSize = false, CancellationToken ct = default) => throw new NotSupportedException();

        public Task StartAsync(string nameOrId, CancellationToken ct = default) => Outcome(StartErrors, nameOrId);

        public Task KillAsync(string nameOrId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task RestartAsync(string nameOrId, CancellationToken ct = default) => Outcome(RestartErrors, nameOrId);

        private static Task Outcome(Dictionary<string, Exception> errors, string name)
            => errors.TryGetValue(name, out var error) ? Task.FromException(error) : Task.CompletedTask;

        public Task<IReadOnlyDictionary<string, ContainerStats>> GetStatsAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<ContainerItem?> InspectAsync(string nameOrId, bool includeSize = false, CancellationToken ct = default) => throw new NotSupportedException();

        public Task CopyAsync(string source, string target, bool followLink = false, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoImages : IWslcImageService
    {
        public Task<IReadOnlyList<ImageItem>> ListAsync(bool includeIntermediate = false, bool includeDigests = false, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ImageItem>>([]);

        public Task PullAsync(string imageRef, bool allTags = false, IProgress<string>? progress = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteAsync(string imageRef, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<string> InspectAsync(string imageRef, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
