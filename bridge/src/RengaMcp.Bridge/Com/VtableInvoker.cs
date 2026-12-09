using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace RengaMcp.Bridge.Com;

/// <summary>
/// Calls the whitelisted record members (<see cref="RecordCalls"/>) directly through the vtable of the exact
/// dual interface. Renga runs out of process, so the vtable belongs to the COM proxy, which marshals the
/// records using the registered type library (the interfaces are [oleautomation]).
///
/// Safety: before the first call of a member its vtable slot is compared with the live type information
/// (<c>IDispatch::GetTypeInfo</c> → vtable interface of the dual dispinterface → <c>FUNCDESC.oVft</c>).
/// If the type information is unavailable or differs, the call is refused, so a different Renga version
/// can never make the bridge call a wrong method.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class VtableInvoker
{
    private static readonly ConcurrentDictionary<(Guid Iid, string Member), string?> SlotCheck = new();

    public static object? Invoke(object comObject, Guid iid, ComMember member, RecordShape shape, object?[] args)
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
                var problem = SlotCheck.GetOrAdd((iid, member.Interface + "." + member.Name + "/" + member.Kind), _ => CheckSlot(itf, member));
                if (problem is not null)
                {
                    throw new Errors.BridgeException(Errors.ErrorCodes.ApiMismatch,
                        $"Refusing vtable call {member}: {problem}", new { member = member.Signature, vtable_slot = member.VtableSlot });
                }

                return Call(itf, member.VtableSlot, shape, args);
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

    private static object? Call(IntPtr itf, int slot, RecordShape shape, object?[] args)
    {
        var fn = (*(IntPtr**)itf)[slot];
        int hr;
        object? result;
        switch (shape)
        {
            case RecordShape.Point2DOut:
            {
                Point2D r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point2D*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.Point3DOut:
            {
                Point3D r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point3D*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.Vector3DOut:
            {
                Vector3D r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Vector3D*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.CubeOut:
            {
                Cube r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Cube*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.IndexToThreeFloats:
            {
                float x, y, z;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, float*, float*, float*, int>)fn)(itf, (int)args[0]!, &x, &y, &z);
                result = new[] { x, y, z };
                break;
            }

            case RecordShape.TwoPoint2DToInterface:
            {
                IntPtr p = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point2D, Point2D, IntPtr*, int>)fn)(itf, (Point2D)args[0]!, (Point2D)args[1]!, &p);
                result = TakeInterface(hr, p);
                break;
            }

            case RecordShape.PointTwoVectorsToInterface:
            {
                IntPtr p = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point3D, Vector3D, Vector3D, IntPtr*, int>)fn)(
                    itf, (Point3D)args[0]!, (Vector3D)args[1]!, (Vector3D)args[2]!, &p);
                result = TakeInterface(hr, p);
                break;
            }

            case RecordShape.GuidOut:
            {
                Guid r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.GuidToInterface:
            {
                IntPtr p = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid, IntPtr*, int>)fn)(itf, (Guid)args[0]!, &p);
                result = TakeInterface(hr, p);
                break;
            }

            case RecordShape.Placement3DOut:
            {
                Placement3D r;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Placement3D*, int>)fn)(itf, &r);
                result = r;
                break;
            }

            case RecordShape.Placement3DIn:
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Placement3D, int>)fn)(itf, (Placement3D)args[0]!);
                result = null;
                break;

            case RecordShape.TwoPoint3DToInterface:
            {
                IntPtr p = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point3D, Point3D, IntPtr*, int>)fn)(itf, (Point3D)args[0]!, (Point3D)args[1]!, &p);
                result = TakeInterface(hr, p);
                break;
            }

            case RecordShape.ThreePoint2DToInterface:
            {
                IntPtr p = IntPtr.Zero;
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Point2D, Point2D, Point2D, IntPtr*, int>)fn)(
                    itf, (Point2D)args[0]!, (Point2D)args[1]!, (Point2D)args[2]!, &p);
                result = TakeInterface(hr, p);
                break;
            }

            case RecordShape.Curve2DArrayToInterface:
            {
                var psa = CurveArray((object[])args[0]!);
                try
                {
                    IntPtr p = IntPtr.Zero;
                    hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)fn)(itf, psa, &p);
                    result = TakeInterface(hr, p);
                }
                finally
                {
                    DestroyArray(psa);
                }

                break;
            }

            case RecordShape.Vector3DIn:
                hr = ((delegate* unmanaged[Stdcall]<IntPtr, Vector3D, int>)fn)(itf, (Vector3D)args[0]!);
                result = null;
                break;

            default:
                throw new InvalidOperationException("Unknown record shape " + shape);
        }

        if (hr < 0)
        {
            throw new ComCallException("Renga returned an error HRESULT.", hr);
        }

        return result;
    }

    private const ushort VtDispatch = 9;
    private static readonly Guid Curve2DIid = Generated.RengaApi.InterfaceIds[Generated.RengaApi.ICurve2D.InterfaceName];

    /// <summary>SAFEARRAY of VT_DISPATCH holding the ICurve2D interface pointers (SafeArrayPutElement adds a reference).</summary>
    private static IntPtr CurveArray(object[] curves)
    {
        var psa = SafeArrayCreateVector(VtDispatch, 0, (uint)curves.Length);
        if (psa == IntPtr.Zero)
        {
            throw new ComCallException("SafeArrayCreateVector failed.", unchecked((int)0x8007000E));
        }

        try
        {
            for (var i = 0; i < curves.Length; i++)
            {
                var unknown = Marshal.GetIUnknownForObject(curves[i]);
                try
                {
                    var hr = Marshal.QueryInterface(unknown, in Curve2DIid, out var curve);
                    if (hr < 0)
                    {
                        throw new ComCallException("A curve does not implement ICurve2D.", hr);
                    }

                    try
                    {
                        var index = i;
                        hr = SafeArrayPutElement(psa, &index, curve);
                        if (hr < 0)
                        {
                            throw new ComCallException("SafeArrayPutElement failed.", hr);
                        }
                    }
                    finally
                    {
                        Marshal.Release(curve);
                    }
                }
                finally
                {
                    Marshal.Release(unknown);
                }
            }

            return psa;
        }
        catch
        {
            DestroyArray(psa);
            throw;
        }
    }

    private static void DestroyArray(IntPtr psa)
    {
        var hr = SafeArrayDestroy(psa);
        if (hr < 0)
        {
            Logging.Log.Error($"SafeArrayDestroy failed: 0x{hr:X8}");
        }
    }

    [DllImport("oleaut32.dll")]
    private static extern IntPtr SafeArrayCreateVector(ushort vt, int lowerBound, uint elements);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayPutElement(IntPtr psa, int* indices, IntPtr value);

    [DllImport("oleaut32.dll")]
    private static extern int SafeArrayDestroy(IntPtr psa);

    private static object? TakeInterface(int hr, IntPtr p)
    {
        if (p == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return hr < 0 ? null : Marshal.GetObjectForIUnknown(p);
        }
        finally
        {
            Marshal.Release(p);
        }
    }

    /// <summary>Returns null when the slot matches the live type information, otherwise the reason.</summary>
    private static string? CheckSlot(IntPtr itf, ComMember member)
    {
        IntPtr pti = IntPtr.Zero;
        var getTypeInfo = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)(*(IntPtr**)itf)[4];
        var hr = getTypeInfo(itf, 0, 0, &pti);
        if (hr < 0 || pti == IntPtr.Zero)
        {
            return $"IDispatch::GetTypeInfo failed (0x{hr:X8}); the vtable slot cannot be verified.";
        }

        try
        {
            var ti = (ITypeInfo)Marshal.GetObjectForIUnknown(pti);
            var vtable = VtableTypeInfo(ti);
            var wanted = member.Kind switch
            {
                ComInvokeKind.Method => INVOKEKIND.INVOKE_FUNC,
                ComInvokeKind.PropertyGet => INVOKEKIND.INVOKE_PROPERTYGET,
                _ => INVOKEKIND.INVOKE_PROPERTYPUT,
            };
            vtable.GetTypeAttr(out var pAttr);
            int funcs;
            try
            {
                funcs = Marshal.PtrToStructure<TYPEATTR>(pAttr).cFuncs;
            }
            finally
            {
                vtable.ReleaseTypeAttr(pAttr);
            }

            for (var i = 0; i < funcs; i++)
            {
                vtable.GetFuncDesc(i, out var pfd);
                try
                {
                    var fd = Marshal.PtrToStructure<FUNCDESC>(pfd);
                    if (fd.invkind != wanted)
                    {
                        continue;
                    }

                    vtable.GetDocumentation(fd.memid, out var name, out _, out _, out _);
                    if (!string.Equals(name, member.Name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    return fd.oVft == member.VtableSlot * IntPtr.Size
                        ? null
                        : $"vtable offset {fd.oVft} in the installed Renga differs from slot {member.VtableSlot} of the generated API.";
                }
                finally
                {
                    vtable.ReleaseFuncDesc(pfd);
                }
            }

            return $"member {member.Name} not found in the live type information.";
        }
        catch (COMException ex)
        {
            return "type information is not readable: " + ex.Message;
        }
        finally
        {
            Marshal.Release(pti);
        }
    }

    private static ITypeInfo VtableTypeInfo(ITypeInfo ti)
    {
        ti.GetTypeAttr(out var pAttr);
        TYPEKIND kind;
        try
        {
            kind = Marshal.PtrToStructure<TYPEATTR>(pAttr).typekind;
        }
        finally
        {
            ti.ReleaseTypeAttr(pAttr);
        }

        if (kind != TYPEKIND.TKIND_DISPATCH)
        {
            return ti;
        }

        // For a dual interface, implemented type -1 is the vtable (TKIND_INTERFACE) half.
        ti.GetRefTypeOfImplType(-1, out var href);
        ti.GetRefTypeInfo(href, out var vtable);
        return vtable;
    }
}
