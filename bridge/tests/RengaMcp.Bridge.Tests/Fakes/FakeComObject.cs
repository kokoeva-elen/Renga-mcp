using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Tests.Fakes;

/// <summary>
/// In-memory stand-in for a Renga COM object. Applies the same validation as the real
/// invoker (<see cref="ComMemberGuard"/>): wrong interface, wrong argument count and
/// late-binding-unsafe members are rejected, so tests catch misuse of the API surface.
/// </summary>
public sealed class FakeComObject : IComObject
{
    private readonly Dictionary<ComMember, Func<object?[], object?>> handlers = new();
    private readonly Dictionary<string, Func<IComObject?>> interfaces = new(StringComparer.Ordinal);

    public FakeComObject(string interfaceName)
    {
        InterfaceName = interfaceName;
    }

    public string InterfaceName { get; }

    public List<string> Calls { get; } = new();

    public FakeComObject On(ComMember member, Func<object?[], object?> handler)
    {
        handlers[member] = handler;
        return this;
    }

    public FakeComObject Value(ComMember member, object? value) => On(member, _ => value);

    public FakeComObject Supports(string interfaceName, Func<IComObject?> factory)
    {
        interfaces[interfaceName] = factory;
        return this;
    }

    public object? Invoke(ComMember member, params object?[] args)
    {
        ComMemberGuard.Validate(this, member, args);
        Calls.Add(member.Name);
        if (!handlers.TryGetValue(member, out var handler))
        {
            throw new BridgeException(ErrorCodes.ApiMismatch, $"Fake {InterfaceName} does not implement {member}.");
        }

        return handler(args);
    }

    /// <summary>Record calls use the same handler table, after the record-call validation of the real invoker.</summary>
    public object? InvokeRecord(ComMember member, params object?[] args)
    {
        RecordCalls.Validate(this, member, args);
        Calls.Add(member.Name);
        if (!handlers.TryGetValue(member, out var handler))
        {
            throw new BridgeException(ErrorCodes.ApiMismatch, $"Fake {InterfaceName} does not implement {member}.");
        }

        return handler(args);
    }

    private readonly Dictionary<string, Func<IComObject?>> casts = new(StringComparer.Ordinal);

    /// <summary>Registers what <see cref="ViewAs"/> returns for an interface (QueryInterface by IID).</summary>
    public FakeComObject Casts(string interfaceName, Func<IComObject?> factory)
    {
        casts[interfaceName] = factory;
        return this;
    }

    public IComObject? ViewAs(string interfaceName) =>
        interfaceName == InterfaceName ? this : casts.TryGetValue(interfaceName, out var f) ? f() : null;

    public IComObject? QueryInterfaceByName(string interfaceName)
    {
        if (InterfaceName is not ("IModelObject" or "IEntity"))
        {
            throw new InvalidOperationException("GetInterfaceByName is only available on IModelObject/IEntity.");
        }

        return interfaces.TryGetValue(interfaceName, out var f) ? f() : null;
    }
}
