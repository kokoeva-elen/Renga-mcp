using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Per-request access to the Renga object graph with lazy, cached navigation
/// (application → project → model → object collection) and cancellation checks.
/// </summary>
public sealed class RengaSession
{
    private readonly CancellationToken cancellation;
    private IComObject? project;
    private IComObject? model;
    private IComObject? objects;
    private IComObject? propertyManager;
    private Dictionary<int, LevelInfo>? levels;

    public RengaSession(IComObject application, BridgeOptions options, CancellationToken cancellation)
    {
        Application = application;
        this.cancellation = cancellation;
        Options = options;
    }

    public IComObject Application { get; }

    public BridgeOptions Options { get; }

    public CancellationToken Cancellation => cancellation;

    public bool HasProject => Application.GetBool(RengaApi.IApplication.HasProject);

    /// <summary>IApplication.LastError when HasLastError is set (the SDK samples read it after a failed operation).</summary>
    public string? LastError()
    {
        try
        {
            return Application.GetBool(RengaApi.IApplication.HasLastError) ? Application.GetString(RengaApi.IApplication.LastError) : null;
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.ComError or ErrorCodes.ApiMismatch)
        {
            return null;
        }
    }

    public IComObject Project
    {
        get
        {
            if (project is not null)
            {
                return project;
            }

            if (!HasProject)
            {
                throw new BridgeException(ErrorCodes.NoProject, "No project is open in Renga. Open a project and retry.");
            }

            return project = Application.GetRequiredObject(RengaApi.IApplication.Project);
        }
    }

    public IComObject Model => model ??= Project.GetRequiredObject(RengaApi.IProject.Model);

    /// <summary>The model object collection (IModel.GetObjects). Cached for the request.</summary>
    public IComObject Objects => objects ??= Model.GetRequiredObject(RengaApi.IModel.GetObjects);

    /// <summary>
    /// Drops the cached object collection and levels. Renga's IModel.GetObjects returns a snapshot (verified on
    /// Renga 9.3: a wall created in an operation was not found through the collection fetched before it), so the
    /// cache must be refreshed after every change.
    /// </summary>
    public void InvalidateModelCache()
    {
        objects = null;
        levels = null;
    }

    /// <summary>Operations applied during this request, with their undo status (see OperationRunner).</summary>
    public List<UndoReport> Operations { get; } = new();

    public IComObject PropertyManager => propertyManager ??= Project.GetRequiredObject(RengaApi.IProject.PropertyManager);

    /// <summary>Throws TIMEOUT (via OperationCanceledException) when the request deadline passed.</summary>
    public void Check() => cancellation.ThrowIfCancellationRequested();

    /// <summary>All model object ids (IModelObjectCollection.GetIds).</summary>
    public int[] AllObjectIds() => Objects.GetIntArray(RengaApi.IModelObjectCollection.GetIds);

    /// <summary>Returns the model object or null when the id does not exist.</summary>
    public IComObject? TryGetObject(int id)
    {
        try
        {
            return Objects.GetObject(RengaApi.IModelObjectCollection.GetById, id);
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.InvalidArgument or ErrorCodes.ComError)
        {
            return null;
        }
    }

    public IComObject GetObjectOrThrow(int id) =>
        TryGetObject(id) ?? throw BridgeException.NotFound($"Model object with id {id} was not found.", new { element_id = id });

    /// <summary>Resolves a unique id (GUID string) to the local id via IModel.GetIdFromUniqueIdS.</summary>
    public int? TryResolveUniqueId(string uniqueId)
    {
        if (!Guid.TryParse(uniqueId, out var g))
        {
            throw BridgeException.InvalidArgument("unique_id must be a GUID.", new { unique_id = uniqueId });
        }

        try
        {
            var id = Model.GetInt(RengaApi.IModel.GetIdFromUniqueIdS, GuidArg.Braced(g));
            return id > 0 && TryGetObject(id) is not null ? id : null;
        }
        catch (BridgeException ex) when (ex.Code is ErrorCodes.InvalidArgument or ErrorCodes.ComError)
        {
            return null;
        }
    }

    /// <summary>Levels of the model, keyed by object id (computed once per request).</summary>
    public IReadOnlyDictionary<int, LevelInfo> Levels
    {
        get
        {
            if (levels is not null)
            {
                return levels;
            }

            var result = new Dictionary<int, LevelInfo>();
            var levelType = Catalog.EntityType("Level");
            foreach (var id in AllObjectIds())
            {
                Check();
                var obj = TryGetObject(id);
                if (obj is null || !Catalog.SameGuid(obj.GetString(RengaApi.IModelObject.ObjectTypeS), levelType))
                {
                    continue;
                }

                var level = obj.QueryInterfaceByName(RengaApi.ILevel.InterfaceName);
                var name = level?.GetString(RengaApi.ILevel.LevelName) ?? obj.GetString(RengaApi.IModelObject.Name);
                double? elevation = level is null ? null : level.GetDouble(RengaApi.ILevel.Elevation);
                result[id] = new LevelInfo(id, obj.GetGuidString(RengaApi.IModelObject.UniqueIdS), name, elevation);
            }

            return levels = result;
        }
    }
}

/// <summary>Level data. Elevation is in millimetres (documented for ILevel.Elevation).</summary>
public sealed record LevelInfo(int Id, string UniqueId, string Name, double? ElevationMm);

/// <summary>
/// GUID string format for Renga "*S" members. The Renga SDK 2.50 (Samples/Python/CreateProperty.py and
/// the "dynamic languages" how-to) passes every GUID argument — property ids to RegisterPropertyS/GetS and
/// entity types to AssignPropertyToTypeS — braced and upper case, and compares ObjectTypeS with that form.
/// The older RengaSoftware/SampleScripts also used the plain "D" form for ids; the bridge uses the single
/// SDK form everywhere. Values read from Renga are normalized (<see cref="Com.ComObjectExtensions.NormalizeGuid"/>).
/// </summary>
public static class GuidArg
{
    public static string Braced(Guid g) => g.ToString("B").ToUpperInvariant();
}
