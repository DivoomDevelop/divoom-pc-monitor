using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Divoom.HardwareMonitor;
using static Divoom.HardwareMonitor.DesktopUpdate;

internal static class UpdateChecks
{
    sealed class DownloadHandler(byte[] bytes) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
    }

    public static async Task Run(Action<bool, string> check)
    {
        var bytes = "verified bytes"u8.ToArray();
        var names = new Dictionary<Package, string>
        {
            [Package.Portable] = "win-x64-v1.10.0.zip", [Package.Installer] = "win-x64-v1.10.0-setup.exe",
            [Package.MacArm] = "mac-arm64-v1.10.0.dmg", [Package.MacIntel] = "mac-x64-v1.10.0.dmg"
        };
        JsonElement Release(bool draft = false, bool prerelease = false, string domain = "github.com", string? hash = null) =>
            JsonSerializer.SerializeToElement(new
            {
                tag_name = "v1.10.0", draft, prerelease,
                assets = names.Values.Select(suffix => new
                {
                    name = "DivoomPCMonitor-" + suffix, state = "uploaded", size = bytes.Length,
                    digest = "sha256:" + (hash ?? Convert.ToHexString(SHA256.HashData(bytes))),
                    browser_download_url = $"https://{domain}/DivoomDevelop/divoom-pc-monitor/releases/download/v1.10.0/DivoomPCMonitor-{suffix}"
                })
            });
        var current = new Version(1, 9, 9);
        foreach (var (kind, name) in names)
            check(Select(Release(), current, kind)?.Url.EndsWith(name) == true, $"update chooses {kind} by numeric version and exact asset name");
        check(Select(Release(), new(1, 10, 0), Package.Portable) == null && Select(Release(), new(2, 0, 0), Package.Portable) == null, "no reinstall or downgrade");
        check(Select(Release(draft: true), current, Package.Portable) == null && Select(Release(prerelease: true), current, Package.Portable) == null, "ignore draft and prerelease");
        foreach (var invalid in new[] { Release(domain: "example.org"), Release(hash: "missing") })
        {
            try { Select(invalid, current, Package.Portable); check(false, "untrusted asset was accepted"); }
            catch (InvalidDataException) { check(true, "reject foreign or unverified assets"); }
        }

        bool sending = true;
        var idle = WaitForIdle(() => !sending, default);
        check(!idle.IsCompleted, "active transmission defers the automatic install");
        sending = false;
        await idle.WaitAsync(TimeSpan.FromSeconds(3));
        check(idle.IsCompletedSuccessfully, "installation resumes without a click after sending stops");
        var temp = Directory.CreateTempSubdirectory("divoom-update-");
        try
        {
            var asset = Select(Release(), current, Package.Portable)!;
            using var client = new HttpClient(new DownloadHandler(bytes));
            string path = Path.Combine(temp.FullName, "verified");
            await Download(client, asset, path, default);
            check(File.ReadAllBytes(path).SequenceEqual(bytes), "accept matching SHA-256 and size");
            foreach (var bad in new[] { asset with { Size = bytes.Length - 1 }, asset with { Hash = new string('0', 64) } })
            {
                try { await Download(client, bad, Path.Combine(temp.FullName, Path.GetRandomFileName()), default); check(false, "bad download passed"); }
                catch (InvalidDataException) { check(true, "reject bad size or digest"); }
            }
            string root = temp.CreateSubdirectory("app").FullName;
            string exe = Path.Combine(root, "DivoomPCMonitor.exe");
            File.WriteAllText(exe, "old");
            File.WriteAllText(Path.Combine(root, "notes.txt"), "keep");
            Directory.CreateDirectory(Path.Combine(root, "monitor"));
            File.WriteAllText(Path.Combine(root, "monitor", "version"), "old");
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
                foreach (string file in new[] { "DivoomPCMonitor.exe", "monitor/Divoom.HardwareMonitor.exe", "monitor/Divoom.HardwareMonitor.dll" })
                {
                    using var writer = new StreamWriter(zip.CreateEntry("DivoomPCMonitor/" + file).Open());
                    writer.Write("new");
                }
            buffer.Position = 0;
            var staged = StagePortable(buffer, temp.CreateSubdirectory("stage").FullName);
            string backup = Path.Combine(temp.FullName, "previous");
            try { Replace(root, staged, backup, false, () => throw new IOException("restart failed")); }
            catch (IOException) { }
            check(File.ReadAllText(exe) == "old" && File.Exists(Path.Combine(root, "monitor", "version")), "failed restart rolls back executable and backend");
            bool started = false;
            Replace(root, staged, backup, false, () => started = true);
            check(started && File.ReadAllText(exe) == "new" && File.Exists(Path.Combine(root, "monitor", "Divoom.HardwareMonitor.dll"))
                && File.ReadAllText(Path.Combine(root, "notes.txt")) == "keep", "portable update swaps both components, preserves unrelated files and restarts");
        }
        finally { temp.Delete(true); }
    }
}
