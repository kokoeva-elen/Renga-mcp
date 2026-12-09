using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace RengaMcp.Bridge.Com;

/// <summary>
/// Calls IDispatch::GetIDsOfNames / IDispatch::Invoke directly on a SPECIFIC dual interface
/// pointer (obtained with QueryInterface(IID)).
///
/// Why not Type.InvokeMember: .NET keeps one runtime callable wrapper per COM object identity
/// and late-bound calls go through the object's default IDispatch (QueryInterface(IID_IDispatch)),
/// which for Renga objects is the primary interface (e.g. IModelObject). Members of additional
/// interfaces requested with GetInterfaceByName (ILevelObject, ILevel, IObjectWithMaterial, ...)
/// live in a different dispatch table — DISPIDs are per interface (both ILevelObject.LevelId and
/// IModelObject.ObjectType have DISPID 1 in the type library) — so they must be invoked through
/// that interface's own IDispatch implementation. Every Renga interface is [dual], so the first
/// seven vtable slots of the interface pointer are IUnknown + IDispatch.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class RawDispatch
{
    private const int DispidPropertyPut = -3;
    private const int DispEException = unchecked((int)0x80020009);

    private static readonly int VariantSize = IntPtr.Size == 8 ? 24 : 16;
    private static readonly ConcurrentDictionary<(Guid Iid, string Name), int> DispIdCache = new();

    /// <summary>Invokes a member on the interface <paramref name="iid"/> of <paramref name="comObject"/>.</summary>
    public static object? Invoke(object comObject, Guid iid, string memberName, ushort flags, object?[] args)
    {
        var unknown = Marshal.GetIUnknownForObject(comObject);
        try
        {
            var hr = Marshal.QueryInterface(unknown, in iid, out var itf);
            if (hr < 0)
            {
                throw new ComCallException($"The object does not implement interface {iid:B}.", hr);
            }

            try
            {
                var dispId = DispIdCache.GetOrAdd((iid, memberName), key => GetDispId(itf, key.Name));
                return InvokeCore(itf, dispId, flags, args);
            }
            finally
            {
                Marshal.Release(itf);
            }
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    /// <summary>True when the object implements the interface (QueryInterface succeeds).</summary>
    public static bool Supports(object comObject, Guid iid)
    {
        var unknown = Marshal.GetIUnknownForObject(comObject);
        try
        {
            if (Marshal.QueryInterface(unknown, in iid, out var itf) < 0)
            {
                return false;
            }

            Marshal.Release(itf);
            return true;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    private static int GetDispId(IntPtr dispatch, string name)
    {
        var vtbl = *(IntPtr**)dispatch;
        var getIdsOfNames = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint, uint, int*, int>)vtbl[5];
        var namePtr = Marshal.StringToCoTaskMemUni(name);
        try
        {
            var iidNull = Guid.Empty;
            var names = stackalloc IntPtr[1];
            names[0] = namePtr;
            int dispId;
            var hr = getIdsOfNames(dispatch, &iidNull, names, 1, 0, &dispId);
            if (hr < 0)
            {
                throw new ComCallException($"IDispatch::GetIDsOfNames failed for '{name}'.", hr);
            }

            return dispId;
        }
        finally
        {
            Marshal.FreeCoTaskMem(namePtr);
        }
    }

    private static object? InvokeCore(IntPtr dispatch, int dispId, ushort flags, object?[] args)
    {
        var isPut = (flags & DispatchFlags.PropertyPut) != 0;
        var vtbl = *(IntPtr**)dispatch;
        var invoke = (delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, uint, ushort, DISPPARAMS*, IntPtr, ExcepInfo*, uint*, int>)vtbl[6];

        var count = args.Length;
        var rgvarg = count == 0 ? IntPtr.Zero : Marshal.AllocCoTaskMem(VariantSize * count);
        var result = Marshal.AllocCoTaskMem(VariantSize);
        var initialized = 0;
        try
        {
            NativeMemory.Clear((void*)result, (nuint)VariantSize);
            if (count > 0)
            {
                NativeMemory.Clear((void*)rgvarg, (nuint)(VariantSize * count));

                // DISPPARAMS arguments are stored in reverse order.
                for (var i = 0; i < count; i++)
                {
                    Marshal.GetNativeVariantForObject(args[count - 1 - i], rgvarg + (i * VariantSize));
                    initialized++;
                }
            }

            var namedArg = DispidPropertyPut;
            var parameters = new DISPPARAMS
            {
                rgvarg = rgvarg,
                cArgs = count,
                rgdispidNamedArgs = isPut ? (IntPtr)(&namedArg) : IntPtr.Zero,
                cNamedArgs = isPut ? 1 : 0,
            };
            var iidNull = Guid.Empty;
            var excep = default(ExcepInfo);
            uint argErr = 0;
            var hr = invoke(dispatch, dispId, &iidNull, 0, flags, &parameters, isPut ? IntPtr.Zero : result, &excep, &argErr);
            if (hr < 0)
            {
                throw ToException(hr, ref excep);
            }

            return isPut ? null : Marshal.GetObjectForNativeVariant(result);
        }
        finally
        {
            for (var i = 0; i < initialized; i++)
            {
                _ = VariantClear(rgvarg + (i * VariantSize));
            }

            _ = VariantClear(result);
            if (rgvarg != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(rgvarg);
            }

            Marshal.FreeCoTaskMem(result);
        }
    }

    private static ComCallException ToException(int hr, ref ExcepInfo excep)
    {
        string? description = null;
        if (hr == DispEException)
        {
            description = excep.Description != IntPtr.Zero ? Marshal.PtrToStringBSTR(excep.Description) : null;
            if (excep.Scode != 0)
            {
                hr = excep.Scode;
            }
        }

        foreach (var bstr in new[] { excep.Source, excep.Description, excep.HelpFile })
        {
            if (bstr != IntPtr.Zero)
            {
                Marshal.FreeBSTR(bstr);
            }
        }

        return new ComCallException(description ?? $"IDispatch::Invoke failed (0x{hr:X8}).", hr);
    }

#pragma warning disable SYSLIB1054 // simple blittable signature; kept consistent with the other OLE imports
    [DllImport("oleaut32.dll")]
    private static extern int VariantClear(IntPtr variant);
#pragma warning restore SYSLIB1054

    /// <summary>Blittable EXCEPINFO (BSTRs as pointers, freed manually).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExcepInfo
    {
        public short Code;
        public short Reserved;
        public IntPtr Source;
        public IntPtr Description;
        public IntPtr HelpFile;
        public int HelpContext;
        public IntPtr PvReserved;
        public IntPtr DeferredFillIn;
        public int Scode;
    }
}

/// <summary>Failure HRESULT returned by a raw COM call (mapped like COMException by ComErrorMapper).</summary>
public sealed class ComCallException : Exception
{
    public ComCallException(string message, int hresult)
        : base(message)
    {
        HResult = hresult;
    }
}
