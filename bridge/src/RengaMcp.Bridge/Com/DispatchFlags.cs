namespace RengaMcp.Bridge.Com;

/// <summary>Flags passed to <c>IDispatch::Invoke</c> for a member call.</summary>
public static class DispatchFlags
{
    /// <summary>DISPATCH_METHOD.</summary>
    public const ushort Method = 1;

    /// <summary>DISPATCH_PROPERTYGET.</summary>
    public const ushort PropertyGet = 2;

    /// <summary>DISPATCH_PROPERTYPUT.</summary>
    public const ushort PropertyPut = 4;

    /// <summary>
    /// Methods and property reads are invoked with <c>DISPATCH_METHOD | DISPATCH_PROPERTYGET</c>, the way
    /// late-binding automation clients do it — in particular <c>win32com.client.dynamic</c>, which the
    /// official Renga Python samples (SDK 2.50 Samples/Python) use. A type-library-based IDispatch accepts
    /// the combination for both a <c>[func]</c> and a <c>[propget]</c>, so a member whose kind differs between
    /// the type library and the documentation (e.g. <c>IQuantity.HasValue</c> is a <c>[func]</c>, while the C++
    /// how-to "obtain quantities" reads it as a property) is still called correctly.
    /// Property writes use <c>DISPATCH_PROPERTYPUT</c> with the named argument <c>DISPID_PROPERTYPUT</c>.
    /// </summary>
    public static ushort For(ComInvokeKind kind) => kind switch
    {
        ComInvokeKind.Method or ComInvokeKind.PropertyGet => Method | PropertyGet,
        ComInvokeKind.PropertyPut => PropertyPut,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown invoke kind."),
    };
}
