using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

// Dumps public types / members and static GUID constants of a Renga .NET SDK utility assembly.
var path = args[0];
var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
var extra = args.Length > 2 ? args[2] : dir;
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
{
    foreach (var d in new[] { dir, extra })
    {
        var p = Path.Combine(d, name.Name + ".dll");
        if (File.Exists(p)) return ctx.LoadFromAssemblyPath(p);
    }
    return null;
};
var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
var result = new SortedDictionary<string, object>();
Type[] types;
try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; Console.Error.WriteLine("partial load: " + string.Join("; ", e.LoaderExceptions.Select(x => x!.Message).Distinct())); }
var api = new List<string>();
foreach (var t in types.Where(t => t.IsPublic || t.IsNestedPublic).OrderBy(t => t.FullName))
{
    api.Add($"{(t.IsInterface ? "interface" : t.IsEnum ? "enum" : t.IsValueType ? "struct" : "class")} {t.FullName}" + (t.BaseType != null && t.BaseType != typeof(object) ? $" : {t.BaseType.FullName}" : ""));
    try
    {
        foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            api.Add("    " + m.MemberType + " " + m);
    }
    catch (Exception e) { api.Add("    <members failed: " + e.Message + ">"); }
    var dict = new SortedDictionary<string, string>();
    foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(Guid)))
    {
        try { dict[f.Name] = ((Guid)f.GetValue(null)!).ToString(); }
        catch (Exception e) { dict[f.Name] = "ERROR: " + (e.InnerException?.Message ?? e.Message); }
    }
    foreach (var pr in t.GetProperties(BindingFlags.Public | BindingFlags.Static).Where(p => p.PropertyType == typeof(Guid)))
    {
        try { dict[pr.Name] = ((Guid)pr.GetValue(null)!).ToString(); }
        catch (Exception e) { dict[pr.Name] = "ERROR: " + (e.InnerException?.Message ?? e.Message); }
    }
    if (dict.Count == 0) continue;
    result[t.FullName!] = dict;
}
File.WriteAllText(args[1] + ".json", JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
File.WriteAllLines(args[1] + ".api.txt", api);
Console.WriteLine($"{asm.FullName}: {result.Count} constant classes, {result.Values.Sum(v => ((SortedDictionary<string,string>)v).Count)} GUIDs");
