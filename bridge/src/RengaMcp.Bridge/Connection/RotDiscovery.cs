using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Connection;

/// <summary>A running Renga instance registered in the Running Object Table.</summary>
public sealed record RengaInstanceInfo(string MonikerDisplayName, string? ApiVersion, int? ProcessId);

/// <summary>
/// Parses ROT display names. Per the Renga documentation ("Accessing an existing instance
/// via the ROT"), each instance registers "!Renga Application, ver: 2.6, pid: 1234" and
/// "!{C94A380A-02F2-427B-8FD3-7D6572E16556}".
/// </summary>
public static partial class RotMonikerParser
{
    [GeneratedRegex(@"^!?\s*Renga Application\s*,\s*ver:\s*(?<ver>[^,]+?)\s*,\s*pid:\s*(?<pid>\d+)\s*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RengaMoniker();

    public static RengaInstanceInfo? Parse(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return null;
        }

        var m = RengaMoniker().Match(displayName.Trim());
        if (!m.Success)
        {
            return null;
        }

        int? pid = int.TryParse(m.Groups["pid"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null;
        return new RengaInstanceInfo(displayName.Trim(), m.Groups["ver"].Value.Trim(), pid);
    }
}

/// <summary>Enumerates and binds Renga instances in the Running Object Table.</summary>
[SupportedOSPlatform("windows")]
internal static class RotDiscovery
{
    public static List<RengaInstanceInfo> Enumerate()
    {
        var result = new List<RengaInstanceInfo>();
        ForEachMoniker((name, _, _) =>
        {
            var info = RotMonikerParser.Parse(name);
            if (info is not null)
            {
                result.Add(info);
            }

            return false;
        });
        return result;
    }

    /// <summary>Binds the ROT entry with the given display name; null when it disappeared.</summary>
    public static object? Bind(string displayName)
    {
        object? bound = null;
        ForEachMoniker((name, moniker, rot) =>
        {
            if (!string.Equals(name.Trim(), displayName, StringComparison.Ordinal))
            {
                return false;
            }

            var hr = rot.GetObject(moniker, out var obj);
            if (hr == 0)
            {
                bound = obj;
            }
            else
            {
                Log.Warn($"IRunningObjectTable.GetObject failed with 0x{hr:X8} for '{displayName}'.");
            }

            return true;
        });
        return bound;
    }

    /// <summary>Fallback: first registered instance via ProgID (oleaut32 GetActiveObject).</summary>
    public static object? GetActiveByProgId(string progId)
    {
        if (ComNative.CLSIDFromProgID(progId, out var clsid) != 0)
        {
            return null;
        }

        return ComNative.GetActiveObject(ref clsid, IntPtr.Zero, out var obj) == 0 ? obj : null;
    }

    private static void ForEachMoniker(Func<string, IMoniker, IRunningObjectTable, bool> visitor)
    {
        if (ComNative.GetRunningObjectTable(0, out var rot) != 0 || rot is null)
        {
            throw new BridgeException(ErrorCodes.RengaNotRunning, "The Running Object Table is not accessible (GetRunningObjectTable failed).");
        }

        IEnumMoniker? enumMoniker = null;
        try
        {
            rot.EnumRunning(out enumMoniker);
            var monikers = new IMoniker[1];
            while (enumMoniker.Next(1, monikers, IntPtr.Zero) == 0)
            {
                var moniker = monikers[0];
                IBindCtx? ctx = null;
                try
                {
                    if (ComNative.CreateBindCtx(0, out ctx) != 0)
                    {
                        continue;
                    }

                    string? name = null;
                    try
                    {
                        moniker.GetDisplayName(ctx, null, out name);
                    }
                    catch (COMException)
                    {
                        // Some ROT entries do not provide a display name; skip them.
                    }

                    if (name is not null && name.Contains("Renga", StringComparison.OrdinalIgnoreCase) && visitor(name, moniker, rot))
                    {
                        return;
                    }
                }
                finally
                {
                    if (ctx is not null)
                    {
                        Marshal.ReleaseComObject(ctx);
                    }

                    Marshal.ReleaseComObject(moniker);
                }
            }
        }
        finally
        {
            if (enumMoniker is not null)
            {
                Marshal.ReleaseComObject(enumMoniker);
            }

            Marshal.ReleaseComObject(rot);
        }
    }
}
