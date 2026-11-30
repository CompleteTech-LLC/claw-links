using ClawLinks.Launcher.Application;
using ClawLinks.Launcher.Infrastructure;
using Xunit;

namespace ClawLinks.Launcher.Tests;

public sealed class WindowsIntegrationTests
{
    [WindowsFact]
    public void DefaultPathResolver_OnWindows_UsesLocalAppData()
    {
        var layout = ResolveWithOverride(null);
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClawLinks");
        AssertLayout(layout, root);
    }

    [Fact]
    public void DefaultPathResolver_UsesAnExplicitManagedRootOnEveryPlatform()
    {
        var root = Path.Combine("claw links tests", Guid.NewGuid().ToString("N"));
        AssertLayout(ResolveWithOverride(root), Path.GetFullPath(root));
    }

    private static AppLayout ResolveWithOverride(string? root)
    {
        const string variable = DefaultPathResolver.AppDataRootOverrideEnvironmentVariable;
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, root);
        try
        {
            return new DefaultPathResolver().Resolve();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static void AssertLayout(AppLayout layout, string root)
    {
        Assert.Equal(root, layout.AppDataRoot);
        Assert.Equal(Path.Combine(root, "browser"), layout.BrowserRoot);
        Assert.Equal(Path.Combine(root, "profile"), layout.ProfileRoot);
        Assert.Equal(Path.Combine(root, "browser", "bundle-manifest.json"), layout.BundleManifestPath);
    }

    private sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "Requires Windows LocalApplicationData semantics.";
            }
        }
    }
}
