using System.Globalization;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Com;

/// <summary>Typed helpers on top of <see cref="IComObject.Invoke"/>.</summary>
public static class ComObjectExtensions
{
    public static string GetString(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            null => string.Empty,
            string s => s,
            var other => Convert.ToString(other, CultureInfo.InvariantCulture) ?? string.Empty,
        };

    public static int GetInt(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            int i => i,
            short s => s,
            long l => checked((int)l),
            Enum e => Convert.ToInt32(e, CultureInfo.InvariantCulture),
            null => throw Unexpected(member, "null", "int"),
            var other => Convert.ToInt32(other, CultureInfo.InvariantCulture),
        };

    public static double GetDouble(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            double d => d,
            float f => f,
            int i => i,
            null => throw Unexpected(member, "null", "double"),
            var other => Convert.ToDouble(other, CultureInfo.InvariantCulture),
        };

    public static bool GetBool(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            bool b => b,
            short s => s != 0, // raw VARIANT_BOOL
            int i => i != 0,
            null => throw Unexpected(member, "null", "bool"),
            var other => Convert.ToBoolean(other, CultureInfo.InvariantCulture),
        };

    public static int[] GetIntArray(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            null => Array.Empty<int>(),
            int[] a => a,
            Array a => a.Cast<object>().Select(x => Convert.ToInt32(x, CultureInfo.InvariantCulture)).ToArray(),
            var other => throw Unexpected(member, other.GetType().Name, "int[]"),
        };

    public static string[] GetStringArray(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            null => Array.Empty<string>(),
            string[] a => a,
            Array a => a.Cast<object?>().Select(x => Convert.ToString(x, CultureInfo.InvariantCulture) ?? string.Empty).ToArray(),
            var other => throw Unexpected(member, other.GetType().Name, "string[]"),
        };

    /// <summary>Invokes a member returning an interface; null when the API returned null.</summary>
    public static IComObject? GetObject(this IComObject obj, ComMember member, params object?[] args) =>
        obj.Invoke(member, args) switch
        {
            null => null,
            IComObject c => c,
            var other => throw Unexpected(member, other.GetType().Name, member.ReturnInterface ?? "interface"),
        };

    /// <summary>Same as <see cref="GetObject"/> but throws when the API returned null.</summary>
    public static IComObject GetRequiredObject(this IComObject obj, ComMember member, params object?[] args) =>
        obj.GetObject(member, args)
        ?? throw new BridgeException(ErrorCodes.OperationFailed, $"Renga API {member} returned no object.", new { member = member.Signature });

    /// <summary>Whitelisted record call (<see cref="RecordCalls"/>) returning a record of type <typeparamref name="T"/>.</summary>
    public static T GetRecord<T>(this IComObject obj, ComMember member, params object?[] args)
        where T : struct =>
        obj.InvokeRecord(member, args) switch
        {
            T t => t,
            null => throw Unexpected(member, "null", typeof(T).Name),
            var other => throw Unexpected(member, other.GetType().Name, typeof(T).Name),
        };

    public static void Call(this IComObject obj, ComMember member, params object?[] args) => obj.Invoke(member, args);

    public static void Put(this IComObject obj, ComMember member, object? value) => obj.Invoke(member, value);

    /// <summary>Normalizes GUID strings returned by *S members to lower-case "D" format.</summary>
    public static string GetGuidString(this IComObject obj, ComMember member, params object?[] args) =>
        NormalizeGuid(obj.GetString(member, args));

    public static string NormalizeGuid(string value) =>
        Guid.TryParse(value, out var g) ? g.ToString("D") : value.Trim().ToLowerInvariant();

    private static BridgeException Unexpected(ComMember member, string actual, string expected) =>
        new(ErrorCodes.TypeMismatch, $"Renga API {member} returned {actual}, expected {expected}.", new { member = member.Signature });
}
