using System.Diagnostics;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Export through Renga's own exporters. Documented in the SDK how-to "How to export to IFC, DWG/DXF" and
/// shown by the external sample ExportIfcDwgDxf: IApplication.CreateIfcExportSettings → IIfcExportSettings
/// (version, mapping files, options) → IProject.ExportToIfc2(filePath, overwrite, settings), which returns
/// zero on success. ExportToIfc (without settings) is deprecated in SDK 2.50 and not used.
/// The model is not changed.
/// </summary>
public static class ExportService
{
    private static readonly (string Param, ComMember Member)[] MappingFiles =
    {
        ("parameter_mapping_file", RengaApi.IIfcExportSettings.Put_ParameterMappingFilePath),
        ("type_mapping_file", RengaApi.IIfcExportSettings.Put_TypeMappingFilePath),
        ("layer_mapping_file", RengaApi.IIfcExportSettings.Put_LayerMappingFilePath),
    };

    private static readonly (string Param, ComMember Member)[] Options =
    {
        ("approximate_curves", RengaApi.IIfcExportSettings.Put_ApproximateCurves),
        ("voids_as_reference", RengaApi.IIfcExportSettings.Put_VoidsAsReference),
        ("split_layered_material_into_parts", RengaApi.IIfcExportSettings.Put_SplitObjectsWithLayeredMaterialIntoParts),
        ("geometric_representation_without_cutting", RengaApi.IIfcExportSettings.Put_GeometricRepresentationWithoutCutting),
    };

    /// <summary>bridge method <c>project.export_ifc</c>.</summary>
    public static object ExportIfc(RequestContext ctx)
    {
        var s = ctx.Renga;
        var p = ctx.Params;
        var path = AbsolutePath(p.GetString("file_path", 1024), "file_path");
        if (!path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase))
        {
            throw BridgeException.InvalidArgument("'file_path' must end with .ifc.", new { file_path = path });
        }

        var directory = Path.GetDirectoryName(path);
        if (directory is null || !Directory.Exists(directory))
        {
            throw BridgeException.InvalidArgument("The target directory does not exist.", new { directory });
        }

        var overwrite = p.GetBool("overwrite", false);
        var exists = File.Exists(path);
        if (exists && !overwrite)
        {
            throw BridgeException.InvalidArgument("The file already exists. Pass overwrite=true to replace it.", new { file_path = path });
        }

        var version = p.GetOptionalString("ifc_version", 16) ?? "IFC4";
        if (!string.Equals(version, "IFC4", StringComparison.OrdinalIgnoreCase))
        {
            throw BridgeException.InvalidArgument("Only IFC4 is available: the IfcVersion enumeration of the Renga API has the single value IfcVersion_4.", new { ifc_version = version });
        }

        var mappings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (param, _) in MappingFiles)
        {
            if (p.GetOptionalString(param, 1024) is string value)
            {
                var file = AbsolutePath(value, param);
                if (!File.Exists(file))
                {
                    throw BridgeException.NotFound($"Mapping file '{param}' does not exist.", new { file });
                }

                mappings[param] = file;
            }
        }

        var options = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (param, _) in Options)
        {
            if (p.Has(param))
            {
                options[param] = p.GetBool(param, false);
            }
        }

        var plan = new { file_path = path, overwrite, file_exists = exists, ifc_version = "IFC4", mappings, options };
        if (p.GetBool("dry_run", false))
        {
            return new { dry_run = true, status = "valid", plan };
        }

        s.Check();
        var project = s.Project;
        var settings = s.Application.GetRequiredObject(RengaApi.IApplication.CreateIfcExportSettings);
        settings.Put(RengaApi.IIfcExportSettings.Put_Version, (int)IfcVersion.IfcVersion_4);
        foreach (var (param, member) in MappingFiles)
        {
            if (mappings.TryGetValue(param, out var file))
            {
                settings.Put(member, file);
            }
        }

        foreach (var (param, member) in Options)
        {
            if (options.TryGetValue(param, out var value))
            {
                settings.Put(member, value);
            }
        }

        var watch = Stopwatch.StartNew();
        var result = project.GetInt(RengaApi.IProject.ExportToIfc2, path, overwrite, settings);
        watch.Stop();
        if (result != 0)
        {
            throw new BridgeException(ErrorCodes.OperationFailed, "Renga could not export the project to IFC.",
                new { result_code = result, last_error = s.LastError(), plan });
        }

        var info = new FileInfo(path);
        return new
        {
            dry_run = false,
            status = "exported",
            file_path = path,
            size_bytes = info.Exists ? info.Length : (long?)null,
            duration_ms = watch.ElapsedMilliseconds,
            plan,
            warnings = info.Exists ? Array.Empty<string>() : new[] { "Renga reported success, but the file was not found at the given path." },
        };
    }

    private static string AbsolutePath(string value, string param)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
        {
            throw BridgeException.InvalidArgument($"'{param}' must be an absolute path.", new { value });
        }

        return Path.GetFullPath(value);
    }
}
