namespace DevToolsManager.Core.Util;

/// <summary>
/// Exclusive lock shared between processes (e.g. the desktop UI and a headless <c>setup</c> run
/// at the same time) via an exclusively opened lock file next to the protected file. Guards
/// read-modify-write sequences; atomic writes alone prevent torn files but not lost updates.
/// </summary>
public sealed class CrossProcessLock : IDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly FileStream _stream;

    private CrossProcessLock(FileStream stream) => _stream = stream;

    public static CrossProcessLock Acquire(string lockPath, TimeSpan? timeout = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);
        while (true)
        {
            try
            {
                return new CrossProcessLock(new FileStream(
                    lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None));
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
}
