using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Com;

/// <summary>
/// <see cref="IComObject"/> over a real Renga COM object, viewed through one API interface.
/// Each call QueryInterfaces the exact dual interface (IID from the type library) and invokes
/// the member through that interface's own IDispatch (<see cref="RawDispatch"/>). This is the
/// .NET equivalent of the late-bound access used by the official Renga Python samples, and it is
/// safe for the "additional interfaces" obtained with GetInterfaceByName.
/// GUID-typed members are avoided in favour of the documented "*S" string variants.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DispatchComObject : IComObject
{
    private readonly object raw;
    private readonly ComScope? scope;
    private readonly Guid iid;

    public DispatchComObject(object raw, string interfaceName, ComScope? scope)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (!Marshal.IsComObject(raw))
        {
            throw new ArgumentException("Not a COM object.", nameof(raw));
        }

        if (!RengaApi.InterfaceIds.TryGetValue(interfaceName, out iid))
        {
            throw new ArgumentException("Unknown Renga interface " + interfaceName, nameof(interfaceName));
        }

        this.raw = raw;
        this.scope = scope;
        InterfaceName = interfaceName;
    }

    public string InterfaceName { get; }

    internal object Raw => raw;

    public object? Invoke(ComMember member, params object?[] args)
    {
        ComMemberGuard.Validate(this, member, args);
        var flags = DispatchFlags.For(member.Kind);

        object? result;
        try
        {
            // Interface arguments (e.g. INewEntityArgs, IPropertyDescription) are passed as the underlying COM objects.
            var callArgs = Array.ConvertAll(args, a => a is DispatchComObject d ? d.raw : a);
            result = RawDispatch.Invoke(raw, iid, member.Name, flags, callArgs);
        }
        catch (Exception ex)
        {
            throw ComErrorMapper.Map(ex, member.Signature);
        }

        return Wrap(result, member.ReturnInterface);
    }

    public object? InvokeRecord(ComMember member, params object?[] args)
    {
        var shape = RecordCalls.Validate(this, member, args);
        object? result;
        try
        {
            // Interface arguments (curve arrays) are passed as the underlying COM objects.
            var callArgs = Array.ConvertAll(args, a => a is IComObject[] list ? list.Select(c => (object)((DispatchComObject)c).raw).ToArray() : a);
            result = VtableInvoker.Invoke(raw, iid, member, shape, callArgs);
        }
        catch (BridgeException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw ComErrorMapper.Map(ex, member.Signature);
        }

        return Wrap(result, member.ReturnInterface);
    }

    public IComObject? ViewAs(string interfaceName)
    {
        if (!RengaApi.InterfaceIds.TryGetValue(interfaceName, out var targetIid))
        {
            throw new InvalidOperationException("Unknown Renga interface " + interfaceName);
        }

        try
        {
            return RawDispatch.Supports(raw, targetIid) ? new DispatchComObject(raw, interfaceName, scope) : null;
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            throw ComErrorMapper.Map(ex, "QueryInterface " + interfaceName);
        }
    }

    public IComObject? QueryInterfaceByName(string interfaceName)
    {
        var member = InterfaceName switch
        {
            RengaApi.IModelObject.InterfaceName => RengaApi.IModelObject.GetInterfaceByName,
            RengaApi.IEntity.InterfaceName => RengaApi.IEntity.GetInterfaceByName,
            _ => throw new InvalidOperationException($"GetInterfaceByName is not available on {InterfaceName}."),
        };

        if (!RengaApi.InterfaceIds.TryGetValue(interfaceName, out var targetIid))
        {
            throw new InvalidOperationException("Unknown Renga interface " + interfaceName);
        }

        object? result;
        try
        {
            result = Invoke(member, interfaceName) is DispatchComObject d ? d.raw : null;
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.NotSupported or ErrorCodes.InvalidArgument or ErrorCodes.ComError)
        {
            // The object does not implement the requested additional interface.
            Log.Debug($"GetInterfaceByName({interfaceName}) on {InterfaceName}: {ex.Code}");
            return null;
        }

        if (result is null)
        {
            return null;
        }

        bool supported;
        try
        {
            supported = RawDispatch.Supports(result, targetIid);
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            throw ComErrorMapper.Map(ex, member.Signature);
        }

        if (!supported)
        {
            Log.Debug($"GetInterfaceByName({interfaceName}) returned an object without IID {targetIid:B}.");
            return null;
        }

        return new DispatchComObject(result, interfaceName, scope);
    }

    private object? Wrap(object? result, string? returnInterface)
    {
        if (result is null || result is DBNull)
        {
            return null;
        }

        if (Marshal.IsComObject(result))
        {
            scope?.Track(result);
            return new DispatchComObject(result, returnInterface ?? "IDispatch", scope);
        }

        return result;
    }
}
