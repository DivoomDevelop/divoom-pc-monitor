using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Divoom.HardwareMonitor;

public static class DesktopUpdate
{
    const string Repo = "DivoomDevelop/divoom-pc-monitor";
    public const string Latest = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public enum Package { Portable, Installer, MacArm, MacIntel }
    public sealed record Asset(Version Version, Package Kind, string Url, long Size, string Hash);
    const string WindowsExe = "DivoomPCMonitor.exe";
    const string MacBundle = "DivoomPCMonitor.app";

    public static Asset? Select(JsonElement release, Version current, Package kind)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var tag = release.GetProperty("tag_name").GetString();
        if (tag is not ['v', ..] || !Version.TryParse(tag[1..], out var version)
            || version.Build < 0 || version.Revision >= 0 || tag != "v" + version || version <= current) return null;
        var name = "DivoomPCMonitor-" + (kind switch
        {
            Package.Installer => $"win-x64-{tag}-setup.exe",
            Package.Portable => $"win-x64-{tag}.zip",
            Package.MacArm => $"mac-arm64-{tag}.dmg",
            Package.MacIntel => $"mac-x64-{tag}.dmg",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        string expected = $"https://github.com/{Repo}/releases/download/{tag}/{name}";
        foreach (var item in release.GetProperty("assets").EnumerateArray())
        {
            if (item.GetProperty("name").GetString() != name || item.GetProperty("state").GetString() != "uploaded"
                || item.GetProperty("browser_download_url").GetString() != expected) continue;
            long size = item.GetProperty("size").GetInt64();
            string? digest = item.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (size is > 0 and <= 536870912 && digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal)
                && digest[7..].All(char.IsAsciiHexDigit)) return new(version, kind, expected, size, digest[7..]);
        }
        throw new InvalidDataException("No verified package for this platform.");
    }

    public static async Task Download(HttpClient client, Asset asset, string path, CancellationToken cancel)
    {
        using var response = await client.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long size && size != asset.Size)
            throw new InvalidDataException("Incorrect release size.");
        await using var source = await response.Content.ReadAsStreamAsync(cancel);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, cancel)) > 0)
        {
            if ((total += n) > asset.Size) throw new InvalidDataException("Oversized release.");
            digest.AppendData(buffer, 0, n);
            await file.WriteAsync(buffer.AsMemory(0, n), cancel);
        }
        if (total != asset.Size || !Convert.ToHexString(digest.GetHashAndReset()).Equals(asset.Hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release integrity check failed.");
    }

    public static async Task WaitForIdle(Func<bool> reserve, CancellationToken cancel)
    {
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (reserve()) return;
            await Task.Delay(1000, cancel);
        }
    }

    static (Package Kind, string Root) Location()
    {
        var monitor = new DirectoryInfo(AppContext.BaseDirectory);
        if (monitor.Name != "monitor") throw new InvalidOperationException("Not a packaged desktop app.");
        if (OperatingSystem.IsWindows())
        {
            var root = monitor.Parent!.FullName;
            if (File.Exists(Path.Combine(root, "uninstall.exe")) && File.Exists(Path.Combine(root, "divoom-pc-monitor.exe")))
                return (Package.Installer, root);
            if (File.Exists(Path.Combine(root, WindowsExe))) return (Package.Portable, root);
        }
        if (OperatingSystem.IsMacOS() && monitor.Parent?.Parent?.Parent is { Name: MacBundle } app)
            return (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? Package.MacArm : Package.MacIntel, app.FullName);
        throw new InvalidOperationException("Unsupported desktop layout.");
    }

    // Only the packaged Tauri host supplies its version and PID. CLI probes and tests stay offline.
    internal static async Task Run(string[] args, Action<object> send, Func<bool> reserve, Action release, CancellationToken cancel)
    {
        if (args.Length != 3 || !Version.TryParse(args[1], out var current) || !int.TryParse(args[2], out int host)) return;
        using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DivoomPCMonitor/" + current);
        var cache = Path.Combine(AppSettings.DataDirectory, "desktop-updates");
        void Status(string state, Version? v = null) => send(new { type = "update", state, version = v?.ToString() });
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancel);
            var (kind, root) = Location();
            Directory.CreateDirectory(cache);
            foreach (var old in Directory.EnumerateDirectories(cache, "job-*"))
                if (Guid.TryParseExact(Path.GetFileName(old)[4..], "N", out _) && Directory.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddHours(-1))
                    Cleanup(old);
            while (!cancel.IsCancellationRequested)
            {
                string? job = null;
                bool reserved = false;
                var delay = TimeSpan.FromHours(6);
                try
                {
                    Status("checking");
                    using var manifest = JsonDocument.Parse(await client.GetByteArrayAsync(Latest, cancel));
                    var asset = Select(manifest.RootElement, current, kind);
                    if (asset is null) Status("current");
                    else
                    {
                        // A failed external install must not repeatedly restart the app on launch.
                        var attempt = Path.Combine(cache, $"attempt-{asset.Version}-{kind}");
                        if (File.GetLastWriteTimeUtc(attempt) > DateTime.UtcNow.AddMinutes(-30))
                            throw new IOException("Waiting to retry the previous install.");
                        Status("downloading", asset.Version);
                        job = Directory.CreateDirectory(Path.Combine(cache, "job-" + Guid.NewGuid().ToString("N"))).FullName;
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                        timeout.CancelAfter(TimeSpan.FromMinutes(20));
                        await Download(client, asset, Path.Combine(job, Path.GetFileName(asset.Url)), timeout.Token);
                        Status("ready", asset.Version);
                        await WaitForIdle(reserve, cancel);
                        reserved = true;
                        Status("installing", asset.Version);
                        await LaunchWorker(job, asset, root, host, current, cancel);
                        job = null; // The helper owns these files until the next launch.
                        send(new { type = "update-exit" });
                        return;
                    }
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested)
                {
                    if (reserved) release();
                    AppLog.Write("Update: " + ex.Message);
                    Status("failed");
                    delay = TimeSpan.FromMinutes(30);
                }
                finally { if (job != null) Cleanup(job); }
                await Task.Delay(delay, cancel);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write("Updater: " + ex.Message); }
    }

    static void Cleanup(string job)
    {
        try { if (Directory.Exists(job) && !File.GetAttributes(job).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(job, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write("Update cleanup: " + e.Message); }
    }

    sealed record Plan(Asset Asset, string Root, int Host, int Backend, Version Current);
    static async Task LaunchWorker(string job, Asset asset, string root, int host, Version current, CancellationToken cancel)
    {
        // The updater must not keep the original monitor runtime locked during replacement.
        string executable = Environment.ProcessPath!;
        if (OperatingSystem.IsWindows())
        {
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
            {
                cancel.ThrowIfCancellationRequested();
                if (Path.GetExtension(file) is ".dll" or ".json" || Path.GetFileName(file) == Path.GetFileName(executable))
                    File.Copy(file, Path.Combine(job, Path.GetFileName(file)));
            }
            executable = Path.Combine(job, Path.GetFileName(executable));
        }
        var start = new ProcessStartInfo(executable, "--apply-desktop-update")
        {
            WorkingDirectory = job, CreateNoWindow = true, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using var worker = Process.Start(start) ?? throw new IOException("Could not launch updater.");
        await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new Plan(asset, root, host, Environment.ProcessId, current)));
        worker.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        if (await worker.StandardOutput.ReadLineAsync(timeout.Token) != "READY")
            throw new IOException("Could not stage update.");
    }

    static ProcessStartInfo StartInfo(string executable, params string[] args)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    static void RunTool(string tool, params string[] args)
    {
        using var process = Process.Start(StartInfo(tool, args)) ?? throw new IOException("Could not launch " + tool);
        if (!process.WaitForExit(60000) && !tool.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new TimeoutException(tool);
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException(tool + " failed: " + process.ExitCode);
    }

    static string StageMac(string package, string work)
    {
        var mount = Directory.CreateDirectory(Path.Combine(work, "mount")).FullName;
        string app = Path.Combine(work, MacBundle);
        RunTool("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, package);
        try
        {
            RunTool("/usr/bin/ditto", Path.Combine(mount, MacBundle), app);
            RunTool("/usr/bin/codesign", "--verify", "--strict", app);
            if (!File.Exists(Path.Combine(app, "Contents", "Resources", "monitor", "Divoom.MacMonitor")))
                throw new InvalidDataException("Mac backend missing.");
        }
        finally { RunTool("/usr/bin/hdiutil", "detach", mount); }
        return app;
    }

    public static string StagePortable(Stream archive, string work)
    {
        ZipFile.ExtractToDirectory(archive, work);
        string root = Path.Combine(work, "DivoomPCMonitor");
        foreach (var file in new[] { WindowsExe, "monitor/Divoom.HardwareMonitor.exe", "monitor/Divoom.HardwareMonitor.dll" })
            if (!File.Exists(Path.Combine(root, file))) throw new InvalidDataException("Incomplete portable update.");
        return root;
    }

    // Move only shipped components, never the portable user's entire directory.
    public static void Replace(string root, string staged, string backup, bool mac, Action restart)
    {
        Directory.CreateDirectory(backup);
        var moves = new Stack<(string From, string To)>();
        void Move(string from, string to)
        {
            if (File.Exists(from)) File.Move(from, to);
            else Directory.Move(from, to);
            moves.Push((to, from));
        }
        try
        {
            if (mac)
            {
                Move(root, Path.Combine(backup, MacBundle));
                Move(staged, root);
            }
            else
            {
                foreach (var name in new[] { "monitor", "docs", "README.md", "README.en.md", "THIRD_PARTY_NOTICES.md", WindowsExe })
                {
                    var from = Path.Combine(staged, name);
                    if (!Path.Exists(from)) continue;
                    var to = Path.Combine(root, name);
                    if (Path.Exists(to)) Move(to, Path.Combine(backup, name));
                    Move(from, to);
                }
            }
            restart();
        }
        catch
        {
            while (moves.TryPop(out var undo))
                if (File.Exists(undo.From)) File.Move(undo.From, undo.To);
                else Directory.Move(undo.From, undo.To);
            throw;
        }
    }

    public static int Apply()
    {
        string? work = null;
        bool stopped = false;
        Plan? plan = null;
        void Restart()
        {
            if (OperatingSystem.IsMacOS()) RunTool("/usr/bin/open", plan!.Root);
            else
            {
                var info = StartInfo(Path.Combine(plan!.Root, plan.Asset.Kind == Package.Installer ? "divoom-pc-monitor.exe" : WindowsExe));
                info.WorkingDirectory = plan.Root;
                using var launched = Process.Start(info) ?? throw new IOException("Restart failed.");
            }
        }
        try
        {
            using var input = new StreamReader(Console.OpenStandardInput());
            plan = JsonSerializer.Deserialize<Plan>(input.ReadLine() ?? "") ?? throw new InvalidDataException();
            var asset = plan.Asset;
            string job = Directory.GetCurrentDirectory();
            using var host = Process.GetProcessById(plan.Host);
            using var backend = Process.GetProcessById(plan.Backend);
            var cache = Path.Combine(AppSettings.DataDirectory, "desktop-updates");
            if (Path.GetDirectoryName(job) != cache || !Path.GetFileName(job).StartsWith("job-", StringComparison.Ordinal)
                || !Guid.TryParseExact(Path.GetFileName(job)[4..], "N", out _))
                throw new InvalidDataException("Unexpected updater directory.");
            if (OperatingSystem.IsWindows())
            {
                var expectedHost = asset.Kind == Package.Installer ? "divoom-pc-monitor.exe" : WindowsExe;
                if (asset.Kind is not (Package.Installer or Package.Portable)
                    || !string.Equals(host.MainModule?.FileName, Path.Combine(plan.Root, expectedHost), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(backend.MainModule?.FileName, Path.Combine(plan.Root, "monitor", "Divoom.HardwareMonitor.exe"), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unexpected desktop host.");
            }
            else if (Location() != (asset.Kind, plan.Root)) throw new InvalidDataException("Unexpected Mac app.");
            // A cached file or a message from another process is not an authority for what to install.
            using var client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DivoomPCMonitor/" + plan.Current);
            using var manifest = JsonDocument.Parse(client.GetByteArrayAsync(Latest).GetAwaiter().GetResult());
            if (Select(manifest.RootElement, plan.Current, asset.Kind) != asset)
                throw new InvalidDataException("The published update changed.");
            string package = Path.Combine(job, Path.GetFileName(asset.Url));
            using var file = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length != asset.Size || !Convert.ToHexString(SHA256.HashData(file)).Equals(asset.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Staged update changed.");
            file.Position = 0;
            bool mac = OperatingSystem.IsMacOS();
            string? staged = null;
            if (asset.Kind != Package.Installer)
            {
                var parent = mac ? Directory.GetParent(plan.Root)!.FullName : plan.Root;
                work = Directory.CreateDirectory(Path.Combine(parent, ".divoom-" + Guid.NewGuid().ToString("N"))).FullName;
                staged = mac ? StageMac(package, work) : StagePortable(file, work);
            }
            File.WriteAllText(Path.Combine(cache, $"attempt-{asset.Version}-{asset.Kind}"), DateTime.UtcNow.ToString("O"));
            AppLog.Write("Prepared desktop update " + asset.Version);
            using (var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true }) output.WriteLine("READY");
            if (!backend.WaitForExit(30000) || !host.WaitForExit(30000)) throw new TimeoutException("Desktop still running.");
            stopped = true;
            if (asset.Kind == Package.Installer)
                RunTool(package, "/S", "/UPDATE", "/R");
            else
                Replace(plan.Root, staged!, Path.Combine(work!, "previous"), mac, Restart);
            AppLog.Write("Installed desktop update " + asset.Version);
            return 0;
        }
        catch (Exception e)
        {
            AppLog.Write("Install update failed: " + e.Message);
            if (stopped) try { Restart(); } catch (Exception restart) { AppLog.Write(restart.Message); }
            if (work != null && Directory.Exists(Path.Combine(work, "previous"))) work = null;
            return 1;
        }
        finally { if (work != null) Cleanup(work); }
    }
}
