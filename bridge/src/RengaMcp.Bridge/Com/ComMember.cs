namespace RengaMcp.Bridge.Com;

/// <summary>How a member is invoked through IDispatch.</summary>
public enum ComInvokeKind
{
    /// <summary>DISPATCH_METHOD.</summary>
    Method,

    /// <summary>DISPATCH_PROPERTYGET.</summary>
    PropertyGet,

    /// <summary>DISPATCH_PROPERTYPUT.</summary>
    PropertyPut,
}

/// <summary>
/// Descriptor of one Renga COM API member, generated from the type library of the
/// installed Renga (see tools/gen_renga_api.py). Bridge code never uses string names
/// for Renga members directly.
/// </summary>
/// <param name="Interface">Interface that declares the member (e.g. IModelObject).</param>
/// <param name="Name">Member name as declared in the type library.</param>
/// <param name="Kind">Invocation kind (method / propget / propput).</param>
/// <param name="ParamCount">Number of input parameters (without [out,retval]).</param>
/// <param name="ReturnInterface">Interface returned by the member, or null for scalar results.</param>
/// <param name="LateBindingSafe">
/// False when the member takes or returns a GUID/record (VT_RECORD) that cannot be
/// marshalled through IDispatch from .NET without an interop assembly.
/// </param>
/// <param name="Signature">Human readable signature from the type library.</param>
/// <param name="Deprecated">
/// Deprecation note from the Renga SDK documentation ("Deprecated List", API v2.50), or null.
/// Bridge code must not use deprecated members (enforced by a test).
/// </param>
/// <param name="VtableSlot">
/// Index of the member in the vtable of the dual interface (from the type library, x64). Used only by
/// <see cref="RecordCalls"/> for the whitelisted members that take or return COM records.
/// </param>
public sealed record ComMember(
    string Interface,
    string Name,
    ComInvokeKind Kind,
    int ParamCount,
    string? ReturnInterface,
    bool LateBindingSafe,
    string Signature,
    string? Deprecated = null,
    int VtableSlot = -1)
{
    public override string ToString() => Interface + "." + Name;
}
