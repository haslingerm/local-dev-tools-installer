namespace DevToolsManager.Core.Models;

/// <summary>An install this tool manages — either a .NET SDK or an IDE.</summary>
public union ManagedInstall(SdkInfo, IdeInfo);
