using System.Diagnostics;
using System.Text.Json;
using System.IO.Compression;
using MFFemulator.Server.Protocol;

namespace MFFemulator.Tests;

public sealed class ServerContentRootTests
{
    [Fact]
    public async Task ProductionDllFromForeignWorkingDirectoryServesCssAndVersionWithExplicitContentRoot()
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source is not null && !File.Exists(Path.Combine(source.FullName, "src", "MFFemulator.Server", "wwwroot", "site.css")))
            source = source.Parent;
        Assert.NotNull(source);
        var serverRoot = Path.Combine(source.FullName, "src", "MFFemulator.Server");
        var temp = Path.Combine(source.FullName, ".local", "tmp", "mff-content-root", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = temp,
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[] { typeof(Program).Assembly.Location, "--contentRoot", serverRoot,
            "--MFF:DataDirectory", Path.Combine(temp, "data"), "--urls", "http://127.0.0.1:0" })
            start.ArgumentList.Add(argument);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        using var process = new Process { StartInfo = start };
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) =>
        {
            const string marker = "Now listening on: ";
            if (e.Data?.Contains(marker) == true) listening.TrySetResult(e.Data[(e.Data.IndexOf(marker) + marker.Length)..].Trim());
        };
        try
        {
            process.Start(); process.BeginOutputReadLine();
            var errorRead = process.StandardError.ReadToEndAsync();
            using var client = new HttpClient { BaseAddress = new Uri(await listening.Task.WaitAsync(TimeSpan.FromSeconds(45))) };
            Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);
            var css = await client.GetAsync("/site.css");
            Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
            Assert.Contains(".page-heading", await css.Content.ReadAsStringAsync());
            using var version = await client.PostAsync("/NM/GetVersion", new StringContent(""));
            Assert.True(version.IsSuccessStatusCode);
            var json = new MffPacketCodec().ReadResponse(await version.Content.ReadAsByteArrayAsync(), null, true);
            Assert.Contains("\"err\":0", json);
        }
        finally
        {
            if (process.Id > 0 && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(temp, true); }
            catch (UnauthorizedAccessException error)
            {
                // Windows may deny removal of a just-closed SQLite WAL shared-memory sidecar.
                // Keep this disposable test artifact under the ignored project cache.
                Console.WriteLine($"Temporary content-root test data retained at {temp}: {error.Message}");
            }
        }
    }

    [Fact]
    public async Task BundleEachRoutesServeMappedZipBytesAndDoNotCacheMissingFiles()
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source is not null && !File.Exists(Path.Combine(source.FullName, "src", "MFFemulator.Server", "wwwroot", "site.css")))
            source = source.Parent;
        Assert.NotNull(source);
        var serverRoot = Path.Combine(source.FullName, "src", "MFFemulator.Server");
        var temp = Path.Combine(source.FullName, ".local", "tmp", "mff-bundle-each", Guid.NewGuid().ToString("N"));
        var bundleRoot = Path.Combine(temp, "bundle_each");
        Directory.CreateDirectory(bundleRoot);
        var fileName = "0123456789ABCDEF0123456789ABCDEF.zip";
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("anim_fixture").Open());
            writer.Write("Synthetic route fixture; not a game animation or resource-version verification.");
        }
        var payload = buffer.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(bundleRoot, fileName), payload);
        var manifest = Path.Combine(temp, "bundle-each-manifest.json");
        await File.WriteAllTextAsync(manifest, JsonSerializer.Serialize(new Dictionary<string, string>
        {
            [fileName] = fileName,
        }));
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = temp,
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in new[] { typeof(Program).Assembly.Location, "--contentRoot", serverRoot,
            "--MFF:DataDirectory", Path.Combine(temp, "data"), "--MFF:BundleEachDirectory", bundleRoot,
            "--MFF:BundleEachManifest", manifest, "--urls", "http://127.0.0.1:0" })
            start.ArgumentList.Add(argument);
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        using var process = new Process { StartInfo = start };
        var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) =>
        {
            const string marker = "Now listening on: ";
            if (e.Data?.Contains(marker) == true) listening.TrySetResult(e.Data[(e.Data.IndexOf(marker) + marker.Length)..].Trim());
        };
        try
        {
            process.Start(); process.BeginOutputReadLine();
            using var client = new HttpClient { BaseAddress = new Uri(await listening.Task.WaitAsync(TimeSpan.FromSeconds(45))) };
            foreach (var path in new[] { $"/BundleEach/{fileName}",
                $"/mheroesgb/DIST/Android/abcdef0123456789abcdef0123456789/BundleEach/{fileName}?t=1009008750" })
            {
                using var response = await client.GetAsync(path);
                Assert.True(response.IsSuccessStatusCode);
                Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
                Assert.Equal(payload, await response.Content.ReadAsByteArrayAsync());
                Assert.True(response.Headers.CacheControl?.Public);
            }
            foreach (var path in new[] { "/BundleEach/FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF.zip",
                $"/BundleEach/{fileName.ToLowerInvariant()}",
                $"/mheroesgb/DIST/Android/not-a-version/BundleEach/{fileName}" })
            {
                using var missing = await client.GetAsync(path);
                Assert.Equal(System.Net.HttpStatusCode.NotFound, missing.StatusCode);
                Assert.True(missing.Headers.CacheControl?.NoStore);
            }
        }
        finally
        {
            if (process.Id > 0 && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(temp, true); }
            catch (UnauthorizedAccessException error) { Console.WriteLine($"Temporary BundleEach test data retained at {temp}: {error.Message}"); }
        }
    }
}
