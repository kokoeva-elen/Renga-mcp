using System.Reflection;
using System.Runtime.InteropServices;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;
using RengaMcp.Bridge.Tests.Fakes;

namespace RengaMcp.Bridge.Tests;

public sealed class ComLayerTests
{
    [Fact]
    public void Guard_rejects_member_of_another_interface()
    {
        var obj = new FakeComObject(RengaApi.IModelObject.InterfaceName);
        Assert.Throws<InvalidOperationException>(() => obj.Invoke(RengaApi.IProperty.Name));
    }

    [Fact]
    public void Guard_rejects_wrong_argument_count()
    {
        var obj = new FakeComObject(RengaApi.IModelObjectCollection.InterfaceName);
        Assert.Throws<InvalidOperationException>(() => obj.Invoke(RengaApi.IModelObjectCollection.GetById));
    }

    [Fact]
    public void Guard_refuses_guid_typed_members_for_late_binding()
    {
        Assert.False(RengaApi.IModelObject.ObjectType.LateBindingSafe);
        Assert.False(RengaApi.IPropertyContainer.Get.LateBindingSafe);
        Assert.True(RengaApi.IPropertyContainer.GetS.LateBindingSafe);
        var obj = new FakeComObject(RengaApi.IModelObject.InterfaceName);
        Assert.ThrowsCode(ErrorCodes.NotSupported, () => obj.Invoke(RengaApi.IModelObject.ObjectType));
    }

    [Fact]
    public void Generated_descriptors_match_type_library_semantics()
    {
        // HasValue is a method on IProperty but a property on IParameter: the descriptors keep this apart.
        Assert.Equal(ComInvokeKind.Method, RengaApi.IProperty.HasValue.Kind);
        Assert.Equal(ComInvokeKind.PropertyGet, RengaApi.IParameter.HasValue.Kind);
        Assert.Equal(ComInvokeKind.Method, RengaApi.IQuantity.HasValue.Kind);
        Assert.Equal("IPropertyContainer", RengaApi.IModelObject.GetProperties.ReturnInterface);
        Assert.Equal(1, RengaApi.IProperty.GetLengthValue.ParamCount);
        Assert.Equal(2, RengaApi.IProperty.SetLengthValue.ParamCount);
        Assert.Equal(ComInvokeKind.PropertyPut, RengaApi.INewEntityArgs.Put_HostObjectId.Kind);
        Assert.Equal("c94a380a-02f2-427b-8fd3-7d6572e16556", RengaApi.ApplicationClsid);
        Assert.Equal("Renga.Application.1", RengaApi.ApplicationProgId);
    }

    [Fact]
    public void Generated_enums_match_official_python_sample()
    {
        // RengaSoftware/SampleScripts create_properties.py: Double 1, String 2, ..., Volume 11.
        Assert.Equal(1, (int)PropertyType.PropertyType_Double);
        Assert.Equal(2, (int)PropertyType.PropertyType_String);
        Assert.Equal(6, (int)PropertyType.PropertyType_Enumeration);
        Assert.Equal(8, (int)PropertyType.PropertyType_Length);
        Assert.Equal(11, (int)PropertyType.PropertyType_Volume);
        Assert.Equal(1, (int)LengthUnit.LengthUnit_Millimeters);
        Assert.Equal(3, (int)AreaUnit.AreaUnit_Meters2);
        Assert.Equal(3, (int)VolumeUnit.VolumeUnit_Meters3);
        Assert.Equal(2, (int)MassUnit.MassUnit_Kilograms);
        Assert.Equal(1, (int)AngleUnit.AngleUnit_Degrees);
    }

    [Fact]
    public void Sdk_constants_contain_documented_ids()
    {
        // Room type GUID appears in the official sample properties.json.
        Assert.Equal(new Guid("F1A805FF-573D-F46B-FFBA-57F4BCCAA6ED"), RengaSdkConstants.EntityTypes["Room"]);
        Assert.True(RengaSdkConstants.Quantities.ContainsKey("NetVolume"));
        Assert.True(RengaSdkConstants.Parameters.ContainsKey("WallHeight"));
        Assert.True(RengaSdkConstants.EntityTypes.Count > 100);
    }

    [Fact]
    public void Every_bridge_member_reference_is_late_binding_safe_or_whitelisted_and_not_deprecated()
    {
        // Scans the bridge sources for RengaApi.<Interface>.<Member> references and resolves each one
        // through reflection on the generated descriptors. A reference to a member that takes/returns a
        // GUID or COM structure, or that the SDK documentation lists as deprecated, fails the build check.
        var sourceRoot = FindBridgeSourceRoot();
        var pattern = new System.Text.RegularExpressions.Regex(@"RengaApi\.(I[A-Z]\w*)\.(\w+)");
        var references = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "Generated" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (System.Text.RegularExpressions.Match m in pattern.Matches(File.ReadAllText(file)))
            {
                references.Add(m.Groups[1].Value + "." + m.Groups[2].Value);
            }
        }

        Assert.True(references.Count > 100, "expected the scan to find the bridge's API references, found " + references.Count);
        var problems = new List<string>();
        foreach (var reference in references)
        {
            var parts = reference.Split('.');
            var holder = typeof(RengaApi).GetNestedType(parts[0], BindingFlags.Public);
            if (holder is null)
            {
                problems.Add(reference + ": unknown interface");
                continue;
            }

            if (parts[1] is "InterfaceName" or "InterfaceId")
            {
                continue;
            }

            if (holder.GetField(parts[1], BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not ComMember member)
            {
                problems.Add(reference + ": unknown member");
                continue;
            }

            // Record members are allowed only through the whitelist of Com/RecordCalls.cs (vtable calls).
            if (!member.LateBindingSafe && !RecordCalls.Whitelist.ContainsKey(member))
            {
                problems.Add(reference + ": not late-binding safe and not a whitelisted record call (" + member.Signature + ")");
            }

            if (member.Deprecated is not null)
            {
                problems.Add(reference + ": deprecated (" + member.Deprecated + ")");
            }
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    [Fact]
    public void Sdk_deprecations_are_carried_into_descriptors()
    {
        Assert.True(RengaApi.IProject.ExportToIfc.Deprecated is not null, "ExportToIfc is deprecated in SDK 2.50");
        Assert.True(RengaApi.IModel.CreateOperation.Deprecated is not null, "IModel.CreateOperation is deprecated");
        Assert.True(RengaApi.IProject.CreateOperation.Deprecated is null, "IProject.CreateOperation is the supported way");
        Assert.True(RengaApi.IProject.ExportToIfc2.Deprecated is null);
        Assert.Equal("2.50", RengaApi.SdkApiVersion);
    }

    [Fact]
    public void Dispatch_flags_match_late_binding_automation_clients()
    {
        // win32com.client.dynamic (official Renga Python samples) invokes methods and property reads with
        // DISPATCH_METHOD | DISPATCH_PROPERTYGET; writes use DISPATCH_PROPERTYPUT.
        Assert.Equal((ushort)3, DispatchFlags.For(ComInvokeKind.Method));
        Assert.Equal((ushort)3, DispatchFlags.For(ComInvokeKind.PropertyGet));
        Assert.Equal((ushort)4, DispatchFlags.For(ComInvokeKind.PropertyPut));
        // The case that motivated it: [func] in the type library, read like a property in the C++ how-to.
        Assert.Equal(ComInvokeKind.Method, RengaApi.IQuantity.HasValue.Kind);
        Assert.Equal(ComInvokeKind.PropertyGet, RengaApi.IParameter.HasValue.Kind);
    }

    [Fact]
    public void Legacy_reinforcement_style_type_seen_in_renga_9_3_is_named()
    {
        // Renga 9.3.32980 returns this type for WallParams ReinforcementStyleId; SDK 2.50 constants no longer list it.
        Assert.Equal("ReinforcementStyle", Catalog.TypeName(new Guid("03a52558-573f-46c9-bea5-4760eb7fa485")));
        Assert.Equal(new Guid("03a52558-573f-46c9-bea5-4760eb7fa485"), Catalog.ResolveEntityType("ReinforcementStyle"));
    }

    private static string FindBridgeSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "bridge", "src", "RengaMcp.Bridge");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            candidate = Path.Combine(dir.FullName, "src", "RengaMcp.Bridge");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Bridge sources not found above " + AppContext.BaseDirectory + "; run the tests from the repository.");
    }

    [Fact]
    public void Error_mapper_maps_hresults()
    {
        Assert.Equal(ErrorCodes.RengaBusy, ComErrorMapper.CodeFor(ComErrorMapper.RpcECallRejected));
        Assert.Equal(ErrorCodes.RengaBusy, ComErrorMapper.CodeFor(ComErrorMapper.RpcEServerCallRetryLater));
        Assert.Equal(ErrorCodes.RengaDisconnected, ComErrorMapper.CodeFor(ComErrorMapper.RpcSServerUnavailable));
        Assert.Equal(ErrorCodes.RengaDisconnected, ComErrorMapper.CodeFor(ComErrorMapper.RpcEDisconnected));
        Assert.Equal(ErrorCodes.ApiMismatch, ComErrorMapper.CodeFor(ComErrorMapper.DispEUnknownName));
        Assert.Equal(ErrorCodes.TypeMismatch, ComErrorMapper.CodeFor(ComErrorMapper.DispETypeMismatch));
        Assert.Equal(ErrorCodes.ComError, ComErrorMapper.CodeFor(ComErrorMapper.EFail));
        Assert.Equal("0x80010001", ComErrorMapper.Hex(ComErrorMapper.RpcECallRejected));
    }

    [Fact]
    public void Error_mapper_unwraps_target_invocation()
    {
        var ex = new TargetInvocationException(new COMException("busy", ComErrorMapper.RpcECallRejected));
        var mapped = ComErrorMapper.Map(ex, "IX.Y");
        Assert.Equal(ErrorCodes.RengaBusy, mapped.Code);
        var passthrough = ComErrorMapper.Map(BridgeException.NotFound("x"), "m");
        Assert.Equal(ErrorCodes.NotFound, passthrough.Code);
    }

    [Fact]
    public void Catalog_resolves_names_and_guids()
    {
        Assert.Equal(RengaSdkConstants.EntityTypes["Wall"], Catalog.ResolveEntityType("wall"));
        var g = Guid.NewGuid();
        Assert.Equal(g, Catalog.ResolveEntityType(g.ToString()));
        var ex = Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Catalog.ResolveEntityType("Walls"));
        Assert.Contains("Wall", System.Text.Json.JsonSerializer.Serialize(ex.Details));
        Assert.Equal("Wall", Catalog.TypeName("{" + RengaSdkConstants.EntityTypes["Wall"].ToString().ToUpperInvariant() + "}"));
        Assert.Equal("Unknown", Catalog.TypeName(Guid.NewGuid()));
        Assert.Equal(RengaSdkConstants.Quantities["NetVolume"], Catalog.ResolveQuantity("netvolume"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Catalog.ResolveParameter("NoSuchParameter"));
    }

    [Fact]
    public void Units_are_centralized()
    {
        Assert.Equal("mm", Units.ForPropertyType(PropertyType.PropertyType_Length));
        Assert.Equal("m2", Units.ForPropertyType(PropertyType.PropertyType_Area));
        Assert.Equal("m3", Units.ForQuantityType(QuantityType.QuantityType_Volume));
        Assert.Equal("mm", Units.ForQuantityType(QuantityType.QuantityType_Elevation));
        Assert.Null(Units.ForPropertyType(PropertyType.PropertyType_String));
        var (unit, confirmed, _) = Units.ForParameterType(ParameterType.ParameterType_Length);
        Assert.Equal("mm", unit);
        Assert.True(confirmed);
        var (u2, c2, note) = Units.ForParameterType(ParameterType.ParameterType_Angle);
        Assert.Null(u2);
        Assert.False(c2);
        Assert.NotNull(note);
    }

    [Fact]
    public void Guid_argument_format_follows_sdk_samples()
    {
        var g = new Guid("f1a805ff-573d-f46b-ffba-57f4bccaa6ed");
        Assert.Equal("{F1A805FF-573D-F46B-FFBA-57F4BCCAA6ED}", GuidArg.Braced(g));
        Assert.Equal("f1a805ff-573d-f46b-ffba-57f4bccaa6ed", ComObjectExtensions.NormalizeGuid("{F1A805FF-573D-F46B-FFBA-57F4BCCAA6ED}"));
    }

    [Fact]
    public void Com_scope_tolerates_non_com_objects_and_double_dispose()
    {
        var scope = new ComScope();
        scope.Track(new object());
        scope.Dispose();
        scope.Dispose();
        Assert.Throws<ObjectDisposedException>(() => scope.Track(new object()));
    }
}
