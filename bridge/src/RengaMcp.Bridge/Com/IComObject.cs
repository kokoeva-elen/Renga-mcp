namespace RengaMcp.Bridge.Com;

/// <summary>
/// Abstraction over a Renga COM object viewed through one API interface.
/// The real implementation (<see cref="DispatchComObject"/>) uses IDispatch late binding;
/// tests use an in-memory fake with the same validation rules.
/// </summary>
public interface IComObject
{
    /// <summary>Name of the Renga interface this wrapper represents (e.g. "IModelObject").</summary>
    string InterfaceName { get; }

    /// <summary>
    /// Invokes a member. Returns <c>null</c>, a scalar (string, int, double, bool, int[], string[])
    /// or an <see cref="IComObject"/> when the member returns an interface.
    /// </summary>
    object? Invoke(ComMember member, params object?[] args);

    /// <summary>
    /// Invokes one of the whitelisted members that take or return COM records (<see cref="RecordCalls"/>)
    /// through the interface vtable. Returns a record (<see cref="Point2D"/>, <see cref="Point3D"/>,
    /// <see cref="Vector3D"/>, <see cref="Cube"/>), <c>float[]</c>, an <see cref="IComObject"/> or null.
    /// </summary>
    object? InvokeRecord(ComMember member, params object?[] args);

    /// <summary>
    /// Requests an additional interface through GetInterfaceByName (available on IModelObject
    /// and IEntity). Returns null when the object does not support it.
    /// </summary>
    IComObject? QueryInterfaceByName(string interfaceName);

    /// <summary>
    /// Views the same COM object through another Renga interface (QueryInterface by IID), e.g. the IDispatch
    /// returned by IPort.PortConnectionParams as IPortPipeParams. Returns null when it is not supported.
    /// </summary>
    IComObject? ViewAs(string interfaceName);
}

/// <summary>Validation shared by all <see cref="IComObject"/> implementations.</summary>
public static class ComMemberGuard
{
    public static void Validate(IComObject target, ComMember member, object?[] args)
    {
        if (!string.Equals(member.Interface, target.InterfaceName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Programming error: member {member} invoked on an object wrapped as {target.InterfaceName}.");
        }

        if (!member.LateBindingSafe)
        {
            throw new Errors.BridgeException(Errors.ErrorCodes.NotSupported,
                $"API member {member} uses GUID/record (VT_RECORD) arguments that cannot be passed through IDispatch late binding.",
                new { member = member.Signature });
        }

        var expected = member.Kind == ComInvokeKind.PropertyPut ? 1 : member.ParamCount;
        if (args.Length != expected)
        {
            throw new InvalidOperationException(
                $"Programming error: member {member} expects {expected} argument(s), got {args.Length}.");
        }
    }
}
