using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using System.Net;

namespace Jellyfin.Plugin.TrailerManager.Services;

/// <summary>Controls the companion downloader without exposing its private credentials.</summary>
public sealed class TrailerManagerService
{
    private sealed record ResolvedPath(string Path, string Source);

    private readonly object _gate = new();
    private readonly Queue<string> _output = new();
    private readonly string _managedPackageDirectory;
    private readonly IServerApplicationHost _serverApplicationHost;
    private Process? _activeProcess;
    private Task? _activeOperation;
    private bool _running;
    private bool _installing;
    private bool _uninstalling;

    public static TrailerManagerService? Current { get; private set; }
    private int? _exitCode;
    private string? _error;
    private string? _installError;
    private DateTimeOffset? _started;
    private DateTimeOffset? _finished;

    public TrailerManagerService(IApplicationPaths applicationPaths, IServerApplicationHost serverApplicationHost)
    {
        _managedPackageDirectory = Path.Combine(applicationPaths.DataPath, "trailer-manager");
        _serverApplicationHost = serverApplicationHost;
        Current = this;
    }

    public object GetSettings()
    {
        var json = TryReadConfig();
        return new
        {
            maxDownloadAttemptsPerRun = ReadInt(json, "max_download_attempts_per_run", 10),
            secondsBetweenDownloads = ReadInt(json, "seconds_between_downloads", 5),
            noEnglishRetryDays = ReadInt(json, "no_english_retry_days", 30),
            failedRetryDays = ReadInt(json, "failed_retry_days", 7),
            dryRun = ReadBool(json, "dry_run", true),
            trailerDestinationMode = ReadString(json, "trailer_destination_mode", "central"),
            trailerFolder = ReadString(json, "trailer_folder", ""),
            enabledResolutions = ReadIntArray(json, "enabled_resolutions", new[] { 1080, 720 }),
            hasLibrarySelection = json["enabled_library_ids"] is JsonArray,
            enabledLibraryIds = ReadStringArray(json, "enabled_library_ids", Array.Empty<string>()),
            movieLibraryNames = ReadStringArray(json, "movie_library_names", Array.Empty<string>()),
            tvLibraryNames = ReadStringArray(json, "tv_library_names", new[] { "Cartoons", "Shows", "Series" }),
            includeTvSeries = ReadBool(json, "include_tv_series", true)
        };
    }

    /// <summary>
    /// Returns connection settings without ever returning stored API key values.
    /// </summary>
    public object GetConnectionSettings()
    {
        var config = TryReadConfig();
        var storedUrl = ReadString(config, "jellyfin_url", "").Trim();
        var storedUserId = ReadString(config, "jellyfin_user_id", "").Trim();
        var jellyfinApiKey = ReadString(config, "jellyfin_api_key", "").Trim();
        var tmdbApiKey = ReadString(config, "tmdb_api_key", "").Trim();
        var detectedUrl = DetectLocalJellyfinUrl();
        var normalizedStoredUrl = storedUrl.TrimEnd('/');
        var isLegacyDefaultUrl = string.Equals(
            normalizedStoredUrl,
            "http://127.0.0.1:8096",
            StringComparison.OrdinalIgnoreCase);
        var shouldUseDetectedUrl = !string.IsNullOrWhiteSpace(detectedUrl) &&
            (string.IsNullOrWhiteSpace(storedUrl) || isLegacyDefaultUrl);
        return new
        {
            jellyfinUrl = shouldUseDetectedUrl ? detectedUrl : storedUrl,
            detectedJellyfinUrl = detectedUrl,
            jellyfinUserId = storedUserId.StartsWith("PASTE_", StringComparison.OrdinalIgnoreCase) ? "" : storedUserId,
            hasJellyfinApiKey = !string.IsNullOrWhiteSpace(jellyfinApiKey) && !jellyfinApiKey.StartsWith("PASTE_", StringComparison.OrdinalIgnoreCase),
            hasTmdbApiKey = !string.IsNullOrWhiteSpace(tmdbApiKey) && !tmdbApiKey.StartsWith("PASTE_", StringComparison.OrdinalIgnoreCase)
        };
    }

    /// <summary>
    /// Saves Jellyfin/TMDb credentials. Secret values are write-only in the dashboard.
    /// Blank secret fields leave existing values untouched unless the matching clear flag is set.
    /// </summary>
    public object SaveConnectionSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var jellyfinUrl = GetString(settings, "jellyfinUrl", "").Trim();
        if (string.IsNullOrWhiteSpace(jellyfinUrl))
            jellyfinUrl = DetectLocalJellyfinUrl();

        if (!Uri.TryCreate(jellyfinUrl, UriKind.Absolute, out var parsedUrl) ||
            (parsedUrl.Scheme != Uri.UriSchemeHttp && parsedUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(parsedUrl.UserInfo) ||
            !string.IsNullOrEmpty(parsedUrl.Query) ||
            !string.IsNullOrEmpty(parsedUrl.Fragment))
        {
            throw new ArgumentException("Enter a valid Jellyfin HTTP or HTTPS base URL without embedded credentials, query text, or a fragment.", "jellyfinUrl");
        }

        jellyfinUrl = parsedUrl.ToString().TrimEnd('/');
        var userId = GetString(settings, "jellyfinUserId", "").Trim();
        if (!Guid.TryParse(userId, out _))
            throw new ArgumentException("Enter a valid Jellyfin user ID, or use the detected signed-in user.", "jellyfinUserId");

        var jellyfinApiKey = GetString(settings, "jellyfinApiKey", "").Trim();
        var tmdbApiKey = GetString(settings, "tmdbApiKey", "").Trim();
        var clearJellyfinApiKey = GetBool(settings, "clearJellyfinApiKey", false);
        var clearTmdbApiKey = GetBool(settings, "clearTmdbApiKey", false);

        lock (_gate)
        {
            if (_running || _installing)
                throw new InvalidOperationException("Cannot change connection settings while a scan or downloader installation is running.");

            var activePackage = Path.GetFullPath(PackageDirectory());
            var managedPackage = Path.GetFullPath(_managedPackageDirectory);
            if (!string.Equals(activePackage, managedPackage, StringComparison.Ordinal))
                throw new InvalidOperationException("Run Install / update downloader first. API keys are only saved in the private Jellyfin-managed package directory.");

            var root = ReadConfig();
            root["jellyfin_url"] = jellyfinUrl;
            root["jellyfin_user_id"] = userId;

            if (clearJellyfinApiKey)
                root["jellyfin_api_key"] = "";
            else if (!string.IsNullOrWhiteSpace(jellyfinApiKey))
                root["jellyfin_api_key"] = jellyfinApiKey;

            if (clearTmdbApiKey)
                root["tmdb_api_key"] = "";
            else if (!string.IsNullOrWhiteSpace(tmdbApiKey))
                root["tmdb_api_key"] = tmdbApiKey;

            WriteConfig(root);
        }

        return GetConnectionSettings();
    }

    private string DetectLocalJellyfinUrl()
    {
        try
        {
            // The downloader runs on this host. Use loopback + Jellyfin's actual HTTP port
            // and let Jellyfin include its configured BaseUrl in the result.
            return _serverApplicationHost.GetApiUrlForLocalAccess(IPAddress.Loopback, allowHttps: false);
        }
        catch
        {
            return "";
        }
    }

    public void SaveSettings(JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var max = GetInt(settings, "maxDownloadAttemptsPerRun", 10);
        var delay = GetInt(settings, "secondsBetweenDownloads", 5);
        var noEnglish = GetInt(settings, "noEnglishRetryDays", 30);
        var failed = GetInt(settings, "failedRetryDays", 7);
        var dryRun = GetBool(settings, "dryRun", true);
        var destinationMode = GetString(settings, "trailerDestinationMode", "central").Trim().ToLowerInvariant();
        var trailerFolder = GetString(settings, "trailerFolder", "").Trim();
        var enabledResolutions = GetIntArray(settings, "enabledResolutions", new[] { 1080, 720 });
        var enabledLibraryIds = settings.ContainsKey("enabledLibraryIds")
            ? GetGuidArray(settings, "enabledLibraryIds")
            : null;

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
            if (_running || _installing) throw new InvalidOperationException("Cannot change settings while a scan or downloader installation is running.");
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
            if (enabledLibraryIds is not null)
            {
                var libraryArray = new JsonArray();
                foreach (var libraryId in enabledLibraryIds)
                    libraryArray.Add(libraryId);
                root["enabled_library_ids"] = libraryArray;
            }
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
        else AddConfigDiagnostics(config, diagnostics);
        if (!File.Exists(python.Path)) diagnostics.Add("Python executable not found: " + python.Path);

        string[] output;
        bool running;
        bool installing;
        int? exitCode;
        string? error;
        string? installError;
        DateTimeOffset? started;
        DateTimeOffset? finished;
        lock (_gate)
        {
            output = _output.ToArray();
            running = _running;
            installing = _installing;
            exitCode = _exitCode;
            error = _error;
            installError = _installError;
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
            isInstalling = installing,
            installError,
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
            if (_uninstalling) throw new InvalidOperationException("Trailer Manager is being uninstalled.");
            if (_running || _installing) throw new InvalidOperationException("A trailer scan or downloader installation is already running.");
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
            ConfigureManagedRuntime(start, PackageDirectory());

            _running = true;
            _exitCode = null;
            _error = null;
            _started = DateTimeOffset.Now;
            _finished = null;
            _output.Clear();
            _activeOperation = Task.Run(() => ExecuteAsync(start));
        }
    }

    /// <summary>
    /// Prepares or updates the companion downloader in Jellyfin's persistent data directory.
    /// Existing credentials, retry state, logs, and manual queue files are preserved.
    /// </summary>
    public void StartInstall()
    {
        lock (_gate)
        {
            if (_uninstalling)
                throw new InvalidOperationException("Trailer Manager is being uninstalled.");
            if (_running || _installing)
                throw new InvalidOperationException("A scan or downloader installation is already running.");
            if (!OperatingSystem.IsLinux())
                throw new InvalidOperationException("The automatic installer currently supports Linux only.");
            if (!string.IsNullOrWhiteSpace(Plugin.Instance?.Configuration.PackageDirectory) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TRAILER_MANAGER_PACKAGE_DIR")))
            {
                throw new InvalidOperationException("Clear the advanced package-directory override and TRAILER_MANAGER_PACKAGE_DIR environment variable before using the managed installer.");
            }

            _installing = true;
            _installError = null;
            _output.Clear();
        }

        _activeOperation = Task.Run(InstallAsync);
    }

    private async Task InstallAsync()
    {
        try
        {
            var pluginPackage = Path.Combine(PluginDirectory(), "trailer_manager_package");
            if (!Directory.Exists(pluginPackage) ||
                !File.Exists(Path.Combine(pluginPackage, "trailer_manager.py")) ||
                !File.Exists(Path.Combine(pluginPackage, "install-linux.sh")))
            {
                throw new DirectoryNotFoundException(
                    "The bundled companion package was not found beside the plugin. Reinstall the plugin from its repository.");
            }

            var previousPackage = ResolvePackageDirectory().Path;
            Directory.CreateDirectory(_managedPackageDirectory);
            CopyPackageDirectory(pluginPackage, _managedPackageDirectory);
            PreserveRuntimeFiles(previousPackage, _managedPackageDirectory);
            SecureConfigFile(Path.Combine(_managedPackageDirectory, "config.json"));

            AddOutput("INSTALL | Prepared the Jellyfin-managed downloader directory: " + _managedPackageDirectory);
            AddOutput("INSTALL | Existing config, logs, retry state, and manual queue files were preserved when present.");
            AddOutput("INSTALL | Creating the Python environment and installing yt-dlp dependencies...");

            var installer = Path.Combine(_managedPackageDirectory, "install-linux.sh");
            var start = new ProcessStartInfo
            {
                FileName = "/bin/bash",
                WorkingDirectory = _managedPackageDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(installer);
            start.Environment["PYTHONUNBUFFERED"] = "1";
            start.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";
            ConfigureManagedRuntime(start, _managedPackageDirectory);
            start.Environment["DENO_INSTALL"] = Path.Combine(_managedPackageDirectory, ".deno");
            start.Environment["DENO_DIR"] = Path.Combine(_managedPackageDirectory, ".deno", "cache");
            start.Environment["PIP_CACHE_DIR"] = Path.Combine(_managedPackageDirectory, ".cache", "pip");

            using var process = new Process { StartInfo = start };
            if (!TryStartProcess(process))
                return;

            try
            {
            var stdout = CaptureAsync(process.StandardOutput, "INSTALL");
            var stderr = CaptureAsync(process.StandardError, "INSTALL ERROR");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                throw new TimeoutException("Downloader installation exceeded 30 minutes and was stopped. Check network access and the installation output.");
            }

            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException("The downloader installer exited with code " + process.ExitCode + ". Review the installation output above.");

            SecureConfigFile(Path.Combine(_managedPackageDirectory, "config.json"));
            AddOutput("INSTALL | Python environment and yt-dlp installation completed.");
            AddOutput("INSTALL | Open the Trailer Manager settings page to finish setup: confirm Jellyfin/TMDb connection details, select libraries, and choose a writable trailer destination.");
            }
            finally
            {
                ClearActiveProcess(process);
            }
        }
        catch (Exception ex)
        {
            lock (_gate) _installError = ex.Message;
            AddOutput("INSTALL ERROR | " + ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _installing = false;
                _activeOperation = null;
            }
        }
    }

    private static string PluginDirectory()
    {
        var assemblyPath = typeof(TrailerManagerService).Assembly.Location;
        return string.IsNullOrWhiteSpace(assemblyPath)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(assemblyPath) ?? AppContext.BaseDirectory;
    }

    private static void CopyPackageDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("config.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("trailer_manager.log", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("trailer_manager_state.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Trailer Download Manual Queue.txt", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("_state.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.Copy(file, Path.Combine(destination, name), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name.Equals(".venv", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(".deno", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(".cache", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("__pycache__", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyPackageDirectory(directory, Path.Combine(destination, name));
        }
    }

    private static void PreserveRuntimeFiles(string source, string destination)
    {
        if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source) ||
            string.Equals(Path.GetFullPath(source), Path.GetFullPath(destination), StringComparison.Ordinal))
        {
            return;
        }

        var preservedNames = new[]
        {
            "config.json",
            "trailer_manager.log",
            "trailer_manager_state.json",
            "Trailer Download Manual Queue.txt"
        };

        foreach (var name in preservedNames)
        {
            var oldPath = Path.Combine(source, name);
            var newPath = Path.Combine(destination, name);
            if (File.Exists(oldPath) && !File.Exists(newPath))
                File.Copy(oldPath, newPath);
        }
    }

    private async Task ExecuteAsync(ProcessStartInfo start)
    {
        try
        {
            using var process = new Process { StartInfo = start };
            if (!TryStartProcess(process))
                return;

            try
            {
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
            finally
            {
                ClearActiveProcess(process);
            }
        }
        catch (Exception ex)
        {
            lock (_gate) { _error = ex.Message; _finished = DateTimeOffset.Now; }
            AddOutput("ERROR: " + ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _running = false;
                _activeOperation = null;
            }
        }
    }

    private bool TryStartProcess(Process process)
    {
        lock (_gate)
        {
            if (_uninstalling)
                return false;

            _activeProcess = process;
            try
            {
                if (process.Start())
                    return true;

                _activeProcess = null;
                return false;
            }
            catch
            {
                _activeProcess = null;
                throw;
            }
        }
    }

    private void ClearActiveProcess(Process process)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_activeProcess, process))
                _activeProcess = null;
        }
    }

    /// <summary>
    /// Stops any active child process before the plugin removes its managed files.
    /// </summary>
    public void StopForUninstall()
    {
        Task? operation;
        Process? process;
        lock (_gate)
        {
            _uninstalling = true;
            operation = _activeOperation;
            process = _activeProcess;
        }

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The process exited while uninstallation was starting.
            }
            catch (ObjectDisposedException)
            {
                // The operation completed and disposed the process.
            }

            try
            {
                if (!process.WaitForExit(30000))
                    throw new TimeoutException("The downloader process did not stop; managed files were left in place.");
            }
            catch (InvalidOperationException)
            {
                // The process is already stopped.
            }
            catch (ObjectDisposedException)
            {
                // The operation completed and disposed the process.
            }
        }

        if (operation is not null && !operation.Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("The downloader operation did not finish; managed files were left in place.");

        lock (_gate)
        {
            _activeProcess = null;
            _activeOperation = null;
            _running = false;
            _installing = false;
        }

        if (ReferenceEquals(Current, this))
            Current = null;
    }

    private static void ConfigureManagedRuntime(ProcessStartInfo start, string packageDirectory)
    {
        var packageCache = Path.Combine(packageDirectory, ".cache");
        start.Environment["XDG_CACHE_HOME"] = packageCache;

        var denoRoot = Path.Combine(packageDirectory, ".deno");
        var denoBin = Path.Combine(denoRoot, "bin");
        var denoExecutable = Path.Combine(denoBin, "deno");
        if (!File.Exists(denoExecutable))
            return;

        start.Environment["DENO_DIR"] = Path.Combine(denoRoot, "cache");
        start.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        var currentPath = start.Environment.TryGetValue("PATH", out var configuredPath)
            ? configuredPath ?? string.Empty
            : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        start.Environment["PATH"] = denoBin + Path.PathSeparator + currentPath;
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

    private JsonObject TryReadConfig()
    {
        try { return ReadConfig(); }
        catch (FileNotFoundException) { return new JsonObject(); }
    }

    private JsonObject ReadConfig()
    {
        var path = Path.Combine(PackageDirectory(), "config.json");
        if (!File.Exists(path))
            throw new FileNotFoundException("Downloader config.json is missing. Use Install / update downloader to prepare the package first.", path);

        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException("Downloader config.json must contain a JSON object.");
    }

    private void WriteConfig(JsonObject root)
    {
        var path = Path.Combine(PackageDirectory(), "config.json");
        var temp = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                SecureConfigFile(temp);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }

            File.Move(temp, path, true);
            SecureConfigFile(path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void SecureConfigFile(string path)
    {
        if (!File.Exists(path) || OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (PlatformNotSupportedException)
        {
            // Windows and filesystems without Unix permission support use their host ACLs.
        }
    }

    private string PackageDirectory() => ResolvePackageDirectory().Path;

    private string PythonPath() => ResolvePythonExecutable(PackageDirectory()).Path;

    private ResolvedPath ResolvePackageDirectory()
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
        AddCandidate(_managedPackageDirectory, "Jellyfin-managed data directory");
        AddCandidate(Path.Combine(PluginDirectory(), "trailer_manager_package"), "package bundled with the plugin");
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

    private ResolvedPath ResolvePythonExecutable(string packageDirectory)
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

    private static void AddConfigDiagnostics(string path, List<string> diagnostics)
    {
        try
        {
            var config = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (config is null)
            {
                diagnostics.Add("config.json must contain a JSON object.");
                return;
            }

            var requiredKeys = new[]
            {
                "jellyfin_url",
                "jellyfin_user_id",
                "jellyfin_api_key",
                "tmdb_api_key",
                "trailer_folder"
            };
            var incomplete = requiredKeys.Any(key =>
            {
                var value = ReadString(config, key, "").Trim();
                return string.IsNullOrWhiteSpace(value) ||
                    value.StartsWith("PASTE_", StringComparison.OrdinalIgnoreCase) ||
                    value.StartsWith("/path/to/", StringComparison.OrdinalIgnoreCase);
            });

            if (incomplete)
                diagnostics.Add("Finish setup in the Trailer Manager page: enter Jellyfin/TMDb connection details and choose a writable trailer destination.");

            var ytDlp = ReadString(config, "yt_dlp_path", "yt-dlp").Trim();
            var ytDlpFound = Path.IsPathRooted(ytDlp)
                ? File.Exists(ytDlp)
                : FindExecutableOnPath(new[] { ytDlp }) is not null;
            if (!ytDlpFound)
                diagnostics.Add("yt-dlp was not found. Run Install / update downloader or check yt_dlp_path in config.json.");
        }
        catch (JsonException)
        {
            diagnostics.Add("config.json contains invalid JSON.");
        }
        catch (IOException)
        {
            diagnostics.Add("config.json could not be read.");
        }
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

    private static string[] ReadStringArray(JsonObject root, string key, string[] fallback)
    {
        try
        {
            if (root[key] is not JsonArray array) return fallback;
            return array
                .Select(item => item?.GetValue<string>()?.Trim() ?? "")
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return fallback;
        }
    }

    private static string[] GetGuidArray(JsonObject root, string key)
    {
        if (!root.TryGetPropertyValue(key, out var node) || node is null)
            return Array.Empty<string>();
        if (node is not JsonArray array)
            throw new ArgumentException("Selected libraries must be supplied as an array of Jellyfin library IDs.", key);

        var values = new List<string>();
        foreach (var item in array)
        {
            string value;
            try { value = item?.GetValue<string>()?.Trim() ?? ""; }
            catch { throw new ArgumentException("A selected Jellyfin library ID is invalid.", key); }

            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (!Guid.TryParse(value, out _))
                throw new ArgumentException("A selected Jellyfin library ID is invalid.", key);
            if (!values.Contains(value, StringComparer.OrdinalIgnoreCase))
                values.Add(value);
        }

        return values.ToArray();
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
