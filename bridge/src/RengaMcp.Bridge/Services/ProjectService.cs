using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>Application, connection and project-level operations.</summary>
public static class ProjectService
{
    public const string BridgeVersion = "0.3.0";

    /// <summary>bridge method <c>connection.status</c>. Never throws for "Renga not running".</summary>
    public static object Status(RequestContext ctx)
    {
        var connect = ctx.Params.GetBool("connect", true);
        var status = ctx.Provider.GetStatus(connect);
        bool? hasProject = null;
        string? error = status.LastError;
        if (status.Connected)
        {
            try
            {
                hasProject = ctx.Renga.HasProject;
            }
            catch (BridgeException ex)
            {
                error = ex.Message;
            }
        }

        return new
        {
            bridge_version = BridgeVersion,
            platform_supported = status.PlatformSupported,
            renga_running = status.Instances.Count > 0 || status.Connected,
            connected = status.Connected && error is null,
            process_id = status.ProcessId,
            api_version = status.ApiVersion,
            has_project = hasProject,
            can_execute_requests = status.Connected && error is null,
            instances = status.Instances.Select(i => new { process_id = i.ProcessId, api_version = i.ApiVersion, moniker = i.MonikerDisplayName }).ToList(),
            last_error = error,
        };
    }

    /// <summary>bridge method <c>application.info</c>.</summary>
    public static object ApplicationInfo(RequestContext ctx)
    {
        var app = ctx.Renga.Application;
        var status = ctx.Provider.GetStatus(false);
        return new
        {
            product_name = Safe(() => app.GetString(RengaApi.IApplication.ProductName)),
            version = Safe(() => app.GetString(RengaApi.IApplication.VersionS)),
            api_version = status.ApiVersion,
            process_id = status.ProcessId,
            locale = Safe(() => app.GetString(RengaApi.IApplication.GetCurrentLocale)),
            visible = Safe(() => (object)app.GetBool(RengaApi.IApplication.Visible)),
            enabled = Safe(() => (object)app.GetBool(RengaApi.IApplication.Enabled)),
            has_project = app.GetBool(RengaApi.IApplication.HasProject),
            connected_to_collaboration_server = Safe(() => (object)app.GetBool(RengaApi.IApplication.ConnectedToServer)),
            bridge_version = BridgeVersion,
            type_library_source = RengaApi.SourceProductVersion,
        };
    }

    /// <summary>bridge method <c>project.info</c>.</summary>
    public static object ProjectInfo(RequestContext ctx)
    {
        var s = ctx.Renga;
        var project = s.Project;
        var hasFile = project.GetBool(RengaApi.IProject.HasFile);
        var info = project.GetObject(RengaApi.IProject.ProjectInfo);
        var building = project.GetObject(RengaApi.IProject.BuildingInfo);
        var site = project.GetObject(RengaApi.IProject.SiteInfo);
        return new
        {
            file_path = hasFile ? project.GetString(RengaApi.IProject.FilePath) : null,
            has_file = hasFile,
            project_type = ((ProjectType)project.GetInt(RengaApi.IProject.ProjectType)).ToString().Replace("ProjectType_", string.Empty, StringComparison.Ordinal),
            has_unsaved_changes = project.GetBool(RengaApi.IProject.HasUnsavedChanges),
            has_active_operation = project.GetBool(RengaApi.IProject.HasActiveOperation),
            shared = Safe(() => (object)project.GetBool(RengaApi.IProject.Shared)),
            project = info is null ? null : new
            {
                code = info.GetString(RengaApi.IProjectInfo.Code),
                name = info.GetString(RengaApi.IProjectInfo.Name),
                stage = info.GetString(RengaApi.IProjectInfo.Stage),
                description = info.GetString(RengaApi.IProjectInfo.Description),
                unique_id = info.GetGuidString(RengaApi.IProjectInfo.UniqueIdS),
            },
            building = building is null ? null : new
            {
                number = building.GetString(RengaApi.IBuildingInfo.Number),
                name = building.GetString(RengaApi.IBuildingInfo.Name),
                description = building.GetString(RengaApi.IBuildingInfo.Description),
                unique_id = building.GetGuidString(RengaApi.IBuildingInfo.UniqueIdS),
                address = Address(building.GetObject(RengaApi.IBuildingInfo.GetAddress)),
            },
            site = site is null ? null : new
            {
                number = site.GetString(RengaApi.ISiteInfo.Number),
                name = site.GetString(RengaApi.ISiteInfo.Name),
                description = site.GetString(RengaApi.ISiteInfo.Description),
                unique_id = site.GetGuidString(RengaApi.ISiteInfo.UniqueIdS),
                address = Address(site.GetObject(RengaApi.ISiteInfo.GetAddress)),
            },
        };
    }

    /// <summary>bridge method <c>project.save</c>: IProject.Save (only for projects that already have a file).</summary>
    public static object Save(RequestContext ctx)
    {
        var s = ctx.Renga;
        var project = s.Project;
        if (!project.GetBool(RengaApi.IProject.HasFile))
        {
            throw BridgeException.NotSupported("The project has never been saved to a file. Use 'Save as' in Renga first; this tool does not choose file paths.");
        }

        OperationRunner.EnsureNoActiveOperation(s);
        var path = project.GetString(RengaApi.IProject.FilePath);
        var hadChanges = project.GetBool(RengaApi.IProject.HasUnsavedChanges);
        if (ctx.Params.GetBool("dry_run", false))
        {
            return new { dry_run = true, file_path = path, has_unsaved_changes = hadChanges };
        }

        var result = project.GetInt(RengaApi.IProject.Save);
        if (result != 0)
        {
            throw new BridgeException(ErrorCodes.OperationFailed, "Renga could not save the project.", new { result_code = result, last_error = s.LastError(), file_path = path });
        }

        return new { dry_run = false, saved = true, file_path = path, had_unsaved_changes = hadChanges, has_unsaved_changes = project.GetBool(RengaApi.IProject.HasUnsavedChanges) };
    }

    private static object? Address(IComObject? a) => a is null ? null : new
    {
        addressee = a.GetString(RengaApi.IPostalAddress.Addressee),
        address_lines = a.GetStringArray(RengaApi.IPostalAddress.AddressLines),
        postal_box = a.GetString(RengaApi.IPostalAddress.PostalBox),
        town = a.GetString(RengaApi.IPostalAddress.Town),
        region = a.GetString(RengaApi.IPostalAddress.Region),
        postcode = a.GetString(RengaApi.IPostalAddress.Postcode),
        country = a.GetString(RengaApi.IPostalAddress.Country),
    };

    private static object? Safe(Func<object?> read)
    {
        try
        {
            return read();
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.NotSupported or ErrorCodes.ApiMismatch)
        {
            return null;
        }
    }
}
