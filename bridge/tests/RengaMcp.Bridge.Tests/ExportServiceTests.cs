using System.Text.Json;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Services;

namespace RengaMcp.Bridge.Tests;

public sealed class ExportServiceTests : ServiceTestBase
{
    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "renga-mcp-ifc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string J(string s) => JsonSerializer.Serialize(s);

    [Fact]
    public void Ifc_export_uses_export_settings_like_the_sdk_sample()
    {
        var dir = TempDir();
        var mapping = Path.Combine(dir, "export_attr_qto_pset.json");
        File.WriteAllText(mapping, "{}");
        var target = Path.Combine(dir, "model.ifc");

        var dry = Run(ExportService.ExportIfc, $"{{\"file_path\":{J(target)},\"parameter_mapping_file\":{J(mapping)},\"dry_run\":true}}");
        Assert.Equal("valid", dry.GetProperty("status").GetString());
        Assert.False(File.Exists(target), "dry run must not export");

        var r = Run(ExportService.ExportIfc, $"{{\"file_path\":{J(target)},\"parameter_mapping_file\":{J(mapping)},\"voids_as_reference\":true}}");
        Assert.Equal("exported", r.GetProperty("status").GetString());
        Assert.True(r.GetProperty("size_bytes").GetInt64() > 0);
        var settings = Model.LastIfcExportSettings!;
        Assert.Equal((int)IfcVersion.IfcVersion_4, settings["Version"]);
        Assert.Equal(mapping, settings["ParameterMappingFilePath"]);
        Assert.Equal(true, settings["VoidsAsReference"]);
        Assert.False(settings.ContainsKey("ApproximateCurves"), "options that were not given are left at Renga's defaults");

        // Existing file: refused unless overwrite=true.
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ExportService.ExportIfc, $"{{\"file_path\":{J(target)}}}"));
        var again = Run(ExportService.ExportIfc, $"{{\"file_path\":{J(target)},\"overwrite\":true}}");
        Assert.Equal("exported", again.GetProperty("status").GetString());
    }

    [Fact]
    public void Ifc_export_validates_paths_and_reports_renga_failures()
    {
        var dir = TempDir();
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ExportService.ExportIfc, "{\"file_path\":\"relative/model.ifc\"}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ExportService.ExportIfc, $"{{\"file_path\":{J(Path.Combine(dir, "model.txt"))}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ExportService.ExportIfc, $"{{\"file_path\":{J(Path.Combine(dir, "missing", "m.ifc"))}}}"));
        Assert.ThrowsCode(ErrorCodes.NotFound, () => Run(ExportService.ExportIfc,
            $"{{\"file_path\":{J(Path.Combine(dir, "m.ifc"))},\"type_mapping_file\":{J(Path.Combine(dir, "nope.json"))}}}"));
        Assert.ThrowsCode(ErrorCodes.InvalidArgument, () => Run(ExportService.ExportIfc, $"{{\"file_path\":{J(Path.Combine(dir, "m.ifc"))},\"ifc_version\":\"IFC2X3\"}}"));

        Model.IfcExportResult = 5;
        Model.LastError = "Export failed";
        var ex = Assert.ThrowsCode(ErrorCodes.OperationFailed, () => Run(ExportService.ExportIfc, $"{{\"file_path\":{J(Path.Combine(dir, "m.ifc"))}}}"));
        Assert.Contains("Export failed", JsonSerializer.Serialize(ex.Details));
    }
}
