namespace DevToolsManager.Core.Install;

/// <summary>The removed version was not the active one; nothing else changed.</summary>
public sealed record ActiveUnchanged;

/// <summary>The removed version was active; the active pointer now targets <see cref="Version" />.</summary>
public sealed record ActiveSwitched(string Version);

/// <summary>
///     The removed version was active and no other managed version remains: the active pointer was
///     reset (stub for .NET, link and shortcut removed for IDEs).
/// </summary>
public sealed record ActiveCleared;

/// <summary>What an uninstall did to the product's active version.</summary>
public union UninstallOutcome(ActiveUnchanged, ActiveSwitched, ActiveCleared);
