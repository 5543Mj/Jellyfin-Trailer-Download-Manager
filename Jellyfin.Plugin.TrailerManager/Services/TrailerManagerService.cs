using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Jellyfin.Plugin.TrailerManager.Services;

/// <summary>Controls the companion downloader without exposing its private credentials.</summary>
public sealed class TrailerManagerService
{
    private sealed record ResolvedPath(string Path, string Source);

    private readonly object _gate = new();
    private readonly Queue<string> _output = new();
    private bool _running;
    private int? _exitCode;
    private string? _error;
    private DateTimeOffset? _started;
    private DateTimeOffset? _finished;

    public object GetSettings()
    {
        var json = ReadConfig();
        return new
        {
            maxDownloadAttemptsPerRun = ReadInt(json, "max_download_attempts_per_run", 3),
            secondsBetweenDownloads = ReadInt(json, "seconds_between_downloads", 20),
            noEnglishRetryDays = ReadInt(json, "no_english_retry_days", 30),
            failedRetryDays = ReadInt(json, "failed_retry_days", 7),
            dryRun = ReadBool(json, "dry_run", true),
            trailerDestinationMode = ReadString(json, "trailer_destination_mode", "central"),
            trailerFolder = ReadString(json, "trailer_folder", ""),
            enabledResolutions = ReadIntArray(json, "enabled_resolutions", new[] { 1080, 720 })
        };
    }

    public void SaveSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var max = GetInt(settings, "maxDownloadAttemptsPerRun", 3);
        var delay = GetInt(settings, "secondsBetweenDownloads", 20);
        var noEnglish = GetInt(settings, "noEnglishRetryDays", 30);
        var failed = GetInt(settings, "failedRetryDays", 7);
        var dryRun = GetBool(settings, "dryRun", true);
        var destinationMode = GetString(settings, "trailerDestinationMode", "central").Trim().ToLowerInvariant();
        var trailerFolder = GetString(settings, "trailerFolder", "").Trim();
        var enabledResolutions = GetIntArray(settings, "enabledResolutions", new[] { 1080, 720 });

        if (enabledResolutions.Length == 0 || enabledResolutions.Any(value => value is not (480 or 720 or 1080 or 1440)))
            throw new ArgumentException("Enable at least one supported resolution: 480p, 720p, 1080p, or 2K (1440p).", "enabledResolutions");

        if (destinationMode is not ("central" or "alongside"))
            throw new ArgumentException("Choose either the central folder or alongside-media destination.", "trailerDestinationMode");
        if (destinationMode == "central" && string.IsNullOrWhiteSpace(trailerFolder))
            throw new ArgumentException("Enter a central trailer folder, or choose alongside-media mode.", "trailerFolder");

        if (max is < 1 or > 100) throw new ArgumentOutOfRangeException("maxDownloadAttemptsPerRun", "Choose 1–100 downloads per run.");
        if (delay is < 0 or > 3600) throw new ArgumentOutOfRangeException("secondsBetweenDownloads", "Choose 0–3600 seconds.");
        if (noEnglish is < 0 or > 3650) throw new ArgumentOutOfRangeException("noEnglishRetryDays", "Choose 0–3650 days. Set 0 to retry on the next manual scan.");
        if (failed is < 0 or > 3650) throw new ArgumentOutOfRangeException("failedRetryDays", "Choose 0–3650 days. Set 0 to retry on the next manual scan.");

        lock (_gate)
        {
            if (_running) throw new InvalidOperationException("Cannot change settings while a scan is running.");
            var root = ReadConfig();
            root["max_download_attempts_per_run"] = max;
            root["seconds_between_downloads"] = delay;
            root["no_english_retry_days"] = noEnglish;
            root["failed_retry_days"] = failed;
            root["dry_run"] = dryRun;
            root["trailer_destination_mode"] = destinationMode;
            if (!string.IsNullOrWhiteSpace(trailerFolder))
                root["trailer_folder"] = trailerFolder;
            var resolutionArray = new JsonArray();
            foreach (var resolution in enabledResolutions.Distinct().OrderByDescending(value => value))
                resolutionArray.Add(resolution);
            root["enabled_resolutions"] = resolutionArray;
            WriteConfig(root);
        }
    }

    public object GetStatus()
    {
        var package = ResolvePackageDirectory();
        var dir = package.Path;
        var script = Path.Combine(dir, "trailer_manager.py");
        var config = Path.Combine(dir, "config.json");
        var python = ResolvePythonExecutable(dir);
        var diagnostics = new List<string>();
        if (!Directory.Exists(dir)) diagnostics.Add("Package directory not found: " + dir);
        if (!File.Exists(script)) diagnostics.Add("trailer_manager.py not found.");
        if (!File.Exists(config)) diagnostics.Add("config.json not found.");
        if (!File.Exists(python.Path)) diagnostics.Add("Python executable not found: " + python.Path);

        string[] output;
        bool running;
        int? exitCode;
        string? error;
        DateTimeOffset? started;
        DateTimeOffset? finished;
        lock (_gate)
        {
            output = _output.ToArray();
            running = _running;
            exitCode = _exitCode;
            error = _error;
            started = _started;
            finished = _finished;
        }

        var log = Path.Combine(dir, "trailer_manager.log");
        if (output.Length == 0 && File.Exists(log))
        {
            try { output = File.ReadLines(log).TakeLast(60).ToArray(); } catch { }
        }

        var queuePath = Path.Combine(dir, "Trailer Download Manual Queue.txt");
        var queueText = File.Exists(queuePath) ? ReadText(queuePath) : "No manual queue has been generated yet.";

        return new
        {
            isReady = diagnostics.Count == 0,
            diagnostics,
            packageDirectory = dir,
            packageDirectorySource = package.Source,
            pythonExecutable = python.Path,
            pythonExecutableSource = python.Source,
            isRunning = running,
            exitCode,
            error,
            startedAt = started,
            finishedAt = finished,
            recentOutput = output,
            manualQueue = queueText
        };
    }

    public void StartScan()
    {
        lock (_gate)
        {
            if (_running) throw new InvalidOperationException("A trailer scan is already running.");
            var status = (dynamic)GetStatus();
            if (!(bool)status.isReady) throw new InvalidOperationException("Downloader setup is incomplete. Check the status diagnostics.");

            var start = new ProcessStartInfo
            {
                FileName = PythonPath(),
                WorkingDirectory = PackageDirectory(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add("-u");
            start.ArgumentList.Add(Path.Combine(PackageDirectory(), "trailer_manager.py"));
            start.Environment["PYTHONUNBUFFERED"] = "1";

            _running = true;
            _exitCode = null;
            _error = null;
            _started = DateTimeOffset.Now;
            _finished = null;
            _output.Clear();
            _ = Task.Run(() => ExecuteAsync(start));
        }
    }

    private async Task ExecuteAsync(ProcessStartInfo start)
    {
        try
        {
            using var process = new Process { StartInfo = start };
            if (!process.Start()) throw new InvalidOperationException("Could not start Python.");
            var stdout = CaptureAsync(process.StandardOutput, "INFO");
            var stderr = CaptureAsync(process.StandardError, "ERROR");
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            lock (_gate)
            {
                _exitCode = process.ExitCode;
                if (process.ExitCode != 0) _error = "Downloader exited with code " + process.ExitCode + ".";
                _finished = DateTimeOffset.Now;
            }
            AddOutput("Downloader finished with exit code " + process.ExitCode + ".");
        }
        catch (Exception ex)
        {
            lock (_gate) { _error = ex.Message; _finished = DateTimeOffset.Now; }
            AddOutput("ERROR: " + ex.Message);
        }
        finally
        {
            lock (_gate) _running = false;
        }
    }

    private async Task CaptureAsync(StreamReader reader, string prefix)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line) AddOutput(prefix + " | " + line);
    }

    private void AddOutput(string line)
    {
        lock (_gate)
        {
            _output.Enqueue(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + line);
            while (_output.Count > 80) _output.Dequeue();
        }
    }

    private static JsonObject ReadConfig()
    {
        var path = Path.Combine(PackageDirectory(), "config.json");
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException("Downloader config.json must contain a JSON object.");
    }

    private static void WriteConfig(JsonObject root)
    {
        var path = Path.Combine(PackageDirectory(), "config.json");
        var temp = path + ".tmp";
        try
        {
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string PackageDirectory() => ResolvePackageDirectory().Path;

    private static string PythonPath() => ResolvePythonExecutable(PackageDirectory()).Path;

    private static ResolvedPath ResolvePackageDirectory()
    {
        var configured = Plugin.Instance?.Configuration.PackageDirectory;
        if (!string.IsNullOrWhiteSpace(configured))
            return new ResolvedPath(Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim())), "manual override");

        var candidates = new List<(string Path, string Source)>();

        void AddCandidate(string? path, string source)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim()));
                if (!candidates.Any(item => string.Equals(item.Path, fullPath, StringComparison.OrdinalIgnoreCase)))
                    candidates.Add((fullPath, source));
            }
            catch { }
        }

        AddCandidate(Environment.GetEnvironmentVariable("TRAILER_MANAGER_PACKAGE_DIR"), "TRAILER_MANAGER_PACKAGE_DIR environment variable");
        AddCandidate(Path.Combine(AppContext.BaseDirectory, "trailer_manager_package"), "package bundled with the plugin");
        AddCandidate("/opt/trailer-manager/package", "common Linux package location");
        AddCandidate("/opt/trailer-manager", "common Linux package location");
        AddCandidate("/mnt/media/Trailers/trailer_manager_package", "documented server package location");
        AddCandidate("/var/lib/jellyfin/trailer-manager/package", "Jellyfin data location");

        var readyPackage = candidates.FirstOrDefault(item =>
            File.Exists(Path.Combine(item.Path, "trailer_manager.py")) &&
            File.Exists(Path.Combine(item.Path, "config.json")));
        if (!string.IsNullOrWhiteSpace(readyPackage.Path))
            return new ResolvedPath(readyPackage.Path, "automatic detection — " + readyPackage.Source);

        var scriptPackage = candidates.FirstOrDefault(item =>
            File.Exists(Path.Combine(item.Path, "trailer_manager.py")));
        if (!string.IsNullOrWhiteSpace(scriptPackage.Path))
            return new ResolvedPath(scriptPackage.Path, "automatic detection — " + scriptPackage.Source);

        var existingDirectory = candidates.FirstOrDefault(item => Directory.Exists(item.Path));
        if (!string.IsNullOrWhiteSpace(existingDirectory.Path))
            return new ResolvedPath(existingDirectory.Path, "automatic detection — directory found, downloader files incomplete");

        var fallback = candidates.FirstOrDefault();
        return new ResolvedPath(
            fallback.Path ?? Path.Combine(AppContext.BaseDirectory, "trailer_manager_package"),
            "automatic detection — no package found");
    }

    private static ResolvedPath ResolvePythonExecutable(string packageDirectory)
    {
        var configured = Plugin.Instance?.Configuration.PythonExecutable;
        if (!string.IsNullOrWhiteSpace(configured))
            return new ResolvedPath(Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim())), "manual override");

        var candidates = new List<(string Path, string Source)>();
        if (OperatingSystem.IsWindows())
            candidates.Add((Path.Combine(packageDirectory, ".venv", "Scripts", "python.exe"), "package virtual environment"));
        else
            candidates.Add((Path.Combine(packageDirectory, ".venv", "bin", "python"), "package virtual environment"));

        if (!OperatingSystem.IsWindows())
        {
            candidates.Add(("/opt/trailer-manager/venv/bin/python", "common Linux virtual environment"));
            candidates.Add(("/usr/bin/python3", "system Python"));
            candidates.Add(("/usr/local/bin/python3", "system Python"));
        }

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate.Path))
                return new ResolvedPath(Path.GetFullPath(candidate.Path), "automatic detection — " + candidate.Source);
        }

        var pathNames = OperatingSystem.IsWindows()
            ? new[] { "python.exe", "python3.exe" }
            : new[] { "python3", "python" };
        var fromPath = FindExecutableOnPath(pathNames);
        if (fromPath is not null)
            return new ResolvedPath(fromPath, "automatic detection — PATH");

        var fallback = OperatingSystem.IsWindows() ? "python.exe" : "/usr/bin/python3";
        return new ResolvedPath(fallback, "automatic detection — Python not found");
    }

    private static string? FindExecutableOnPath(IEnumerable<string> executableNames)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue)) return null;

        foreach (var directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in executableNames)
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    private static int ReadInt(JsonObject root, string key, int fallback)
    {
        try { return root[key]?.GetValue<int>() ?? fallback; } catch { return fallback; }
    }

    private static bool ReadBool(JsonObject root, string key, bool fallback)
    {
        try { return root[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    private static string ReadString(JsonObject root, string key, string fallback)
    {
        try { return root[key]?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    private static int[] ReadIntArray(JsonObject root, string key, int[] fallback)
    {
        try
        {
            if (root[key] is not JsonArray array) return fallback;
            return array.Select(node => node?.GetValue<int>() ?? 0).Distinct().OrderByDescending(value => value).ToArray();
        }
        catch { return fallback; }
    }

    private static int[] GetIntArray(JsonObject root, string key, int[] fallback)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        if (node is not JsonArray array) throw new ArgumentException("Resolution choices must be a JSON array.", key);
        try
        {
            return array.Select(item => item?.GetValue<int>() ?? 0).Distinct().OrderByDescending(value => value).ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            throw new ArgumentException("Resolution choices must contain whole-number heights.", key);
        }
    }

    private static int GetInt(JsonObject root, string key, int fallback)
    {
        try { return root[key]?.GetValue<int>() ?? fallback; } catch { return fallback; }
    }

    private static bool GetBool(JsonObject root, string key, bool fallback)
    {
        try { return root[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    private static string GetString(JsonObject root, string key, string fallback)
    {
        try { return root[key]?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    private static string ReadText(string path)
    {
        try { return File.ReadAllText(path, Encoding.UTF8); }
        catch { return "The manual queue could not be read."; }
    }
}
