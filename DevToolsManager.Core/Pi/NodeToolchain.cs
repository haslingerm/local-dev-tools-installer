using DevToolsManager.Core.Models;
using DevToolsManager.Core.Platform;

namespace DevToolsManager.Core.Pi;

/// <summary>The managed Node.js installation: its <c>node</c> executable and bundled <c>npm-cli.js</c>.</summary>
public sealed record NodeToolchain(string NodeExecutable, string NpmCli)
{
    /// <summary>The active managed Node.js, or <c>null</c> when none is installed.</summary>
    public static NodeToolchain? FindManaged(IPlatformIntegration platform)
    {
        var activeRoot = Path.Combine(platform.IdeInstallRoot, IdeProductInfo.Slug(IdeProduct.NodeJs), "active");
        var node = Path.Combine(activeRoot, IdeProductInfo.RootMarker(IdeProduct.NodeJs));
        var npmCli = OperatingSystem.IsWindows()
            ? Path.Combine(activeRoot, "node_modules", "npm", "bin", "npm-cli.js")
            : Path.Combine(activeRoot, "lib", "node_modules", "npm", "bin", "npm-cli.js");

        return File.Exists(node) && File.Exists(npmCli) ? new NodeToolchain(node, npmCli) : null;
    }
}
