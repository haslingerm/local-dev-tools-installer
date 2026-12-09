using System.Diagnostics;
using DevToolsManager.Core.Models;

namespace DevToolsManager.Core.Setup;

/// <summary>
/// Synchronous, throttled progress for line-based output: reports phase changes and every
/// 10% of a download (no carriage-return tricks, so logs and CI output stay readable).
/// </summary>
internal sealed class ConsoleProgress(ISetupOutput output, string verb = "downloading") : IProgress<InstallProgress>
{
    private InstallPhase? _lastPhase;
    private int _lastDecile = -1;
    private readonly Stopwatch _sinceLastBytes = Stopwatch.StartNew();

    public void Report(InstallProgress value)
    {
        lock (this)
        {
            if (value.Phase == InstallPhase.Downloading)
            {
                if (value.Message.Length > 0)
                {
                    // "Copying from the install cache...", "... downloading instead."
                    output.WriteLine($"    {value.Message}");
                    _lastDecile = -1;
                }
                else if (value.Percent is { } percent)
                {
                    var decile = (int)(percent / 10);
                    if (decile != _lastDecile)
                    {
                        _lastDecile = decile;
                        output.WriteLine($"    {verb}… {decile * 10}%");
                    }
                }
                else if (_sinceLastBytes.Elapsed > TimeSpan.FromSeconds(5))
                {
                    _sinceLastBytes.Restart();
                    output.WriteLine($"    {verb}… {value.Bytes / 1_048_576} MB");
                }

                _lastPhase = value.Phase;

                return;
            }

            if (value.Phase != _lastPhase)
            {
                _lastPhase = value.Phase;
                var text = string.IsNullOrEmpty(value.Message) ? value.Phase.ToString() : value.Message;
                output.WriteLine($"    {text.ToLowerInvariant().TrimEnd('.')}");
            }
        }
    }
}
