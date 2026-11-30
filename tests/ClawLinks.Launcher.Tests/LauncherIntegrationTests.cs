using ClawLinks.Launcher.Application;
using ClawLinks.Launcher.Cli;
using ClawLinks.Launcher.Infrastructure;
using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace ClawLinks.Launcher.Tests;

public sealed class LauncherIntegrationTests : IDisposable
{
    private const string Url = "https://discord.com/channels/1/2/3?tab=posts&sort=new";
    private const string Policy = """{ "policies": { "DisableTelemetry": true } }""";
    private const string ProfileStateFile = "claw-links-profile-state.json";
    private const string Executable = "bundles/fixture/claw browser.exe";
    private const string PolicyFile = "bundles/fixture/distribution/policies.json";
    private static readonly BrowserSupportFile[] SupportFiles =
    [
        new("bundles/fixture/defaults/pref/local-settings.js", "autoconfig-loader"),
        new("bundles/fixture/mozilla.cfg", "autoconfig-config")
    ];

    private readonly AppLayout _layout;

    public LauncherIntegrationTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "claw links tests", Guid.NewGuid().ToString("N"));
        var browser = Path.Combine(root, "browser");
        _layout = new AppLayout(root, browser, Path.Combine(root, "profile"),
            Path.Combine(root, "policies.json"), Path.Combine(browser, "bundle-manifest.json"),
            Path.Combine(root, "logs", "open.ndjson"));
    }

    [Fact]
    public async Task OpenCommand_LaunchesTheManagedBundleAndAppendsDiagnostics()
    {
        await WriteBundleAsync(includeExecutable: true);
        const string earlier = """{"outcome":"failure","attemptedUrl":"previous attempt"}""";
        Directory.CreateDirectory(Path.GetDirectoryName(_layout.DiagnosticsLogPath)!);
        await File.WriteAllLinesAsync(_layout.DiagnosticsLogPath, [earlier]);

        var starts = 0;
        var service = CreateService(info =>
        {
            starts++;
            Assert.True(File.Exists(Path.Combine(_layout.ProfileRoot, ProfileStateFile)));
            Assert.Equal(Policy, File.ReadAllText(BundlePath(PolicyFile)));
            Assert.Equal(earlier, Assert.Single(File.ReadAllLines(_layout.DiagnosticsLogPath)));
            Assert.Equal(BundlePath(Executable), info.FileName);
            Assert.False(info.UseShellExecute);
            Assert.Equal(["--new-instance", "--profile", _layout.ProfileRoot, Url], info.ArgumentList.ToArray());
        });

        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliRunner.RunAsync(["open", Url], service, output, error, CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal(1, starts);
        Assert.Empty(error.ToString());
        Assert.Contains("Bundle Diagnostics:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("upstream product line: esr", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("package digest: sha256:package", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("installed digest: sha256:installed", output.ToString(), StringComparison.Ordinal);

        var log = await File.ReadAllLinesAsync(_layout.DiagnosticsLogPath);
        Assert.Equal(2, log.Length);
        Assert.Equal(earlier, log[0]);
        using var entry = JsonDocument.Parse(log[1]);
        var record = entry.RootElement;
        Assert.Equal("success", record.GetProperty("outcome").GetString());
        Assert.Equal(Url, record.GetProperty("attemptedUrl").GetString());
        var bundle = record.GetProperty("browserBundle");
        Assert.Equal("esr", bundle.GetProperty("upstreamProductLine").GetString());
        Assert.Equal("sha256:package", bundle.GetProperty("packageDigest").GetString());
        Assert.Equal("sha256:installed", bundle.GetProperty("installedDigest").GetString());
    }

    [Theory]
    [InlineData("file:///tmp/test", "Only http and https URLs are supported.")]
    [InlineData("not-a-url", "not a valid absolute URL")]
    public async Task OpenAsync_InvalidUrlLeavesProfileAndBundleUntouched(string url, string message)
    {
        var service = CreateService(UnexpectedLaunch);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => service.OpenAsync(url, CancellationToken.None));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_layout.ProfileRoot));
        Assert.False(Directory.Exists(_layout.BrowserRoot));
        await AssertFailureLoggedAsync(url, error.Message);
    }

    [Fact]
    public async Task OpenAsync_MissingExecutableStillCreatesProfileAndCopiesPolicy()
    {
        await WriteBundleAsync(includeExecutable: false);
        var service = CreateService(UnexpectedLaunch);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.OpenAsync(Url, CancellationToken.None));

        Assert.Contains("Managed browser bundle executable not found", error.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_layout.ProfileRoot, ProfileStateFile)));
        Assert.Equal(Policy, await File.ReadAllTextAsync(BundlePath(PolicyFile)));
        await AssertFailureLoggedAsync(Url, error.Message);
    }

    [Fact]
    public async Task OpenAsync_MissingSupportFilesReportEachRoleBeforeInstallingPolicy()
    {
        await WriteBundleAsync(includeExecutable: true);
        foreach (var file in SupportFiles)
        {
            File.Delete(BundlePath(file.RelativePath));
        }
        var service = CreateService(UnexpectedLaunch);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.OpenAsync(Url, CancellationToken.None));

        foreach (var file in SupportFiles)
        {
            Assert.Contains(file.Role, error.Message, StringComparison.Ordinal);
        }
        Assert.False(File.Exists(BundlePath(PolicyFile)));
        await AssertFailureLoggedAsync(Url, error.Message);
    }

    private async Task WriteBundleAsync(bool includeExecutable)
    {
        Directory.CreateDirectory(_layout.AppDataRoot);
        await File.WriteAllTextAsync(_layout.PolicyTemplatePath, Policy);

        var manifest = new BrowserBundleManifest(
            SchemaVersion: 1,
            BundleId: "claw-browser-fixture",
            BundleVersion: "fixture",
            Platform: "fixture-x64",
            Architecture: "x64",
            UpstreamProductLine: "esr",
            SourceRevision: "fixture-revision",
            ReleaseChannel: "staging",
            PackageDigest: "sha256:package",
            InstalledDigest: "sha256:installed",
            DisplayName: "Claw Browser Fixture",
            EntryExecutableRelativePath: Executable,
            PolicyRelativePath: PolicyFile,
            SupportFiles: SupportFiles);

        foreach (var file in SupportFiles)
        {
            var path = BundlePath(file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "fixture support file");
        }
        if (includeExecutable)
        {
            await File.WriteAllTextAsync(BundlePath(Executable), "fixture executable");
        }
        await BrowserBundleManifestStore.SaveAsync(_layout.BundleManifestPath, manifest, CancellationToken.None);
    }

    private async Task AssertFailureLoggedAsync(string url, string message)
    {
        var line = Assert.Single(await File.ReadAllLinesAsync(_layout.DiagnosticsLogPath));
        using var entry = JsonDocument.Parse(line);
        Assert.Equal("failure", entry.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(url, entry.RootElement.GetProperty("attemptedUrl").GetString());
        Assert.Equal(message, entry.RootElement.GetProperty("errorMessage").GetString());
    }

    private string BundlePath(string relativePath) =>
        Path.GetFullPath(Path.Combine(_layout.BrowserRoot, relativePath));

    private LinkOpenService CreateService(Action<ProcessStartInfo> start) =>
        new(new TestPathResolver(_layout), new FileSystemBrowserBundleBootstrapper(), new FileSystemProfileBootstrapper(),
            new FileDiagnosticsLogger(), new ProcessBrowserLauncher(new RecordingProcessStarter(start)));

    private static void UnexpectedLaunch(ProcessStartInfo _) =>
        throw new InvalidOperationException("The fixture must not launch a process.");

    public void Dispose()
    {
        if (Directory.Exists(_layout.AppDataRoot))
        {
            Directory.Delete(_layout.AppDataRoot, recursive: true);
        }
    }

    private sealed class TestPathResolver(AppLayout layout) : IPathResolver
    {
        public AppLayout Resolve() => layout;
    }

    private sealed class RecordingProcessStarter(Action<ProcessStartInfo> start) : IProcessStarter
    {
        public void Start(ProcessStartInfo startInfo) => start(startInfo);
    }
}
