namespace DevToolsManager.Core.Models;

/// <summary>
/// Versioned, user-local products installed below <c>ides/&lt;slug&gt;/&lt;version&gt;</c> with a
/// per-product <c>active</c> link: IDEs / editors, plus Node.js (a PATH tool that shares the
/// same install, activation, discovery and cleanup machinery). Adding a new product is one
/// enum entry plus the corresponding rows in <see cref="IdeProductInfo"/>.
/// </summary>
public enum IdeProduct
{
    Rider,
    WebStorm,
    IntelliJ,
    DataGrip,
    VsCode,
    NodeJs,
}

/// <summary>Where a product's catalog lives and how its archives are laid out.</summary>
public enum IdeFamily
{
    JetBrains,
    VsCode,
    NodeJs,
}

/// <summary>
/// Per-product metadata. All callers should go through this table — neither
/// the catalog clients, the installer, nor the UI should hard-code product
/// codes / display names elsewhere.
/// </summary>
public static class IdeProductInfo
{
    public static IdeFamily Family(IdeProduct p) => p switch
    {
        IdeProduct.Rider or IdeProduct.WebStorm or IdeProduct.IntelliJ or IdeProduct.DataGrip => IdeFamily.JetBrains,
        IdeProduct.VsCode => IdeFamily.VsCode,
        IdeProduct.NodeJs => IdeFamily.NodeJs,
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>
    /// Short product code: the JetBrains data-services product code for JetBrains IDEs;
    /// also the key under which the active version is recorded in <c>state.json</c>.
    /// </summary>
    public static string Code(IdeProduct p) => p switch
    {
        IdeProduct.Rider => "RD",
        IdeProduct.WebStorm => "WS",
        IdeProduct.IntelliJ => "IIU",
        IdeProduct.DataGrip => "DG",
        IdeProduct.VsCode => "VSC",
        IdeProduct.NodeJs => "NODE",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>
    /// The <c>productCode</c>s in an installed JetBrains IDE's <c>product-info.json</c> (they differ
    /// from the catalog code for IntelliJ IDEA, whose former Community Edition counts too).
    /// </summary>
    public static IReadOnlyList<string> InstalledProductCodes(IdeProduct p) => p switch
    {
        IdeProduct.IntelliJ => ["IU", "IC"],
        IdeProduct.DataGrip => ["DB"],
        _ => [Code(p)],
    };

    /// <summary>Lowercase identifier used in filesystem layout: <c>ides/&lt;slug&gt;/...</c>.</summary>
    public static string Slug(IdeProduct p) => p switch
    {
        IdeProduct.Rider => "rider",
        IdeProduct.WebStorm => "webstorm",
        IdeProduct.IntelliJ => "intellij",
        IdeProduct.DataGrip => "datagrip",
        IdeProduct.VsCode => "vscode",
        IdeProduct.NodeJs => "node",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>User-facing name (Start Menu, .desktop Name=, UI labels).</summary>
    public static string DisplayName(IdeProduct p) => p switch
    {
        IdeProduct.Rider => "JetBrains Rider",
        IdeProduct.WebStorm => "JetBrains WebStorm",
        IdeProduct.IntelliJ => "IntelliJ IDEA",
        IdeProduct.DataGrip => "JetBrains DataGrip",
        IdeProduct.VsCode => "Visual Studio Code",
        IdeProduct.NodeJs => "Node.js",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>Tagline shown as the shortcut comment / tooltip.</summary>
    public static string Comment(IdeProduct p) => p switch
    {
        IdeProduct.Rider => "The cross-platform .NET IDE",
        IdeProduct.WebStorm => "The smart JavaScript IDE",
        IdeProduct.IntelliJ => "The IDE for Java and Kotlin",
        IdeProduct.DataGrip => "The IDE for databases and SQL",
        IdeProduct.VsCode => "Lightweight code editor with extensions",
        IdeProduct.NodeJs => "JavaScript runtime with npm, npx and corepack",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>WM_CLASS the IDE sets on its X11/Wayland window — used in Linux .desktop StartupWMClass.</summary>
    public static string StartupWmClass(IdeProduct p) => p switch
    {
        IdeProduct.Rider => "jetbrains-rider",
        IdeProduct.WebStorm => "jetbrains-webstorm",
        IdeProduct.IntelliJ => "jetbrains-idea",
        IdeProduct.DataGrip => "jetbrains-datagrip",
        IdeProduct.VsCode => "Code",
        IdeProduct.NodeJs => "",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>GUI applications get a Start Menu / .desktop launcher; PATH tools do not.</summary>
    public static bool HasShortcut(IdeProduct p) => Family(p) != IdeFamily.NodeJs;

    /// <summary>
    /// Directory (relative to the active root) to put on the user's PATH, or <c>null</c> for
    /// products reached via shortcuts only.
    /// </summary>
    public static string? PathEntryForCurrentOs(IdeProduct p) => Family(p) switch
    {
        IdeFamily.NodeJs => OperatingSystem.IsWindows() ? "" : "bin",
        IdeFamily.JetBrains or IdeFamily.VsCode => null,
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>
    /// File (relative to the IDE root) whose presence identifies the root of an extracted
    /// archive — archives may or may not wrap everything in a single inner directory.
    /// </summary>
    public static string RootMarker(IdeProduct p) => Family(p) switch
    {
        IdeFamily.JetBrains => "build.txt",
        IdeFamily.VsCode => Path.Combine("resources", "app", "package.json"),
        IdeFamily.NodeJs => OperatingSystem.IsWindows() ? "node.exe" : Path.Combine("bin", "node"),
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>Process names used to detect a running instance before reinstalling.</summary>
    public static IReadOnlyList<string> ProcessNames(IdeProduct p) => p switch
    {
        IdeProduct.Rider => ["rider64", "rider"],
        IdeProduct.WebStorm => ["webstorm64", "webstorm"],
        IdeProduct.IntelliJ => ["idea64", "idea"],
        IdeProduct.DataGrip => ["datagrip64", "datagrip"],
        IdeProduct.VsCode => ["Code", "code"],
        IdeProduct.NodeJs => ["node"],
        _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
    };

    /// <summary>Path inside the extracted IDE root to the launcher, picked by current OS.</summary>
    public static string LauncherForCurrentOs(IdeProduct p)
    {
        if (OperatingSystem.IsWindows())
        {
            return p switch
            {
                IdeProduct.Rider => "bin/rider64.exe",
                IdeProduct.WebStorm => "bin/webstorm64.exe",
                IdeProduct.IntelliJ => "bin/idea64.exe",
                IdeProduct.DataGrip => "bin/datagrip64.exe",
                IdeProduct.VsCode => "Code.exe",
                IdeProduct.NodeJs => "node.exe",
                _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
            };
        }
        return p switch
        {
            IdeProduct.Rider => "bin/rider.sh",
            IdeProduct.WebStorm => "bin/webstorm.sh",
            IdeProduct.IntelliJ => "bin/idea.sh",
            IdeProduct.DataGrip => "bin/datagrip.sh",
            IdeProduct.VsCode => "code",
            IdeProduct.NodeJs => "bin/node",
            _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
        };
    }

    /// <summary>
    /// Path inside the extracted IDE root to the icon, picked by current OS.
    /// Windows uses the embedded icon in the launcher .exe (IconLocation supports this).
    /// </summary>
    public static string IconForCurrentOs(IdeProduct p)
    {
        if (OperatingSystem.IsWindows())
        {
            return LauncherForCurrentOs(p);
        }
        return p switch
        {
            IdeProduct.Rider => "bin/rider.png",
            IdeProduct.WebStorm => "bin/webstorm.png",
            IdeProduct.IntelliJ => "bin/idea.png",
            IdeProduct.DataGrip => "bin/datagrip.png",
            IdeProduct.VsCode => "resources/app/resources/linux/code.png",
            IdeProduct.NodeJs => "",
            _ => throw new ArgumentOutOfRangeException(nameof(p), p, null),
        };
    }

    public static IReadOnlyList<IdeProduct> All { get; } =
        Enum.GetValues<IdeProduct>();
}
