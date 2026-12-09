using System.Runtime.InteropServices;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Com;

/// <summary>
/// Tracks every runtime callable wrapper (RCW) obtained while serving one request and
/// releases them when the request ends. Without this, thousands of proxies to Renga
/// objects would stay alive until a GC happens to run, keeping objects pinned in the
/// Renga process. The application root object is never released by a scope.
/// </summary>
public sealed class ComScope : IDisposable
{
    private readonly List<object> tracked = new();
    private readonly object? root;
    private bool disposed;

    public ComScope(object? root = null)
    {
        this.root = root;
    }

    public int TrackedCount => tracked.Count;

    public void Track(object comObject)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!ReferenceEquals(comObject, root))
        {
            tracked.Add(comObject);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (!OperatingSystem.IsWindows())
        {
            tracked.Clear();
            return;
        }

        var failures = 0;
        for (var i = tracked.Count - 1; i >= 0; i--)
        {
            try
            {
                if (Marshal.IsComObject(tracked[i]))
                {
                    Marshal.ReleaseComObject(tracked[i]);
                }
            }
            catch (InvalidComObjectException)
            {
                failures++;
            }
        }

        if (failures > 0)
        {
            Log.Debug($"ComScope: {failures} wrapper(s) were already detached.");
        }

        tracked.Clear();
    }
}
