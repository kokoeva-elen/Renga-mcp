using System.Text.Json;
using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Connection;
using RengaMcp.Bridge.Dispatch;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;
using A = RengaMcp.Bridge.Com.Generated.RengaApi;

namespace RengaMcp.Bridge.Tests.Fakes;

public sealed class FakeProperty
{
    public required PropertyType Type { get; init; }

    public object? Value { get; set; }

    public bool FailOnSet { get; set; }
}

public sealed class FakeParameter
{
    public required string Name { get; init; }

    public string? Text { get; init; }

    public ParameterType ParameterType { get; init; } = ParameterType.ParameterType_Double;

    public ParameterValueType ValueType { get; init; } = ParameterValueType.ParameterValueType_Double;

    public object? Value { get; set; }

    public bool ReadOnly { get; init; }
}

public sealed class FakeElement
{
    public required int Id { get; init; }

    public required string Type { get; init; }

    public string Name { get; set; } = string.Empty;

    public Guid UniqueId { get; init; } = Guid.NewGuid();

    public int? LevelId { get; init; }

    /// <summary>ILevelObject.VerticalOffset (mm).</summary>
    public double VerticalOffset { get; set; }

    /// <summary>ILevelObject.PlacementElevation (mm).</summary>
    public double PlacementElevation { get; set; }

    /// <summary>Rows of the ITransform3D returned by GetPlacement().GetTransformFrom(); null = no placement.</summary>
    public double[][]? PlacementMatrix { get; set; }

    /// <summary>Plan baseline (IBaseline2DObject); null = the object has no baseline.</summary>
    public (Point2D Start, Point2D End)? Baseline { get; set; }

    /// <summary>Polyline or closed contour set through a composite curve (takes precedence over Baseline).</summary>
    public (List<Point2D> Points, bool Closed)? Path { get; set; }

    /// <summary>3D baseline (IBaseline3DObject, e.g. beams); null = not supported.</summary>
    public (Point3D Start, Point3D End)? Line3D { get; set; }

    /// <summary>ICurve2D.Curve2DType of the baseline (line segment unless set otherwise).</summary>
    public Curve2DType BaselineType { get; set; } = Curve2DType.Curve2DType_LineSegment;

    /// <summary>Vertices of the exported 3D geometry (IDataExporter.GetObjects3D); null = no geometry.</summary>
    public float[][]? MeshVertices { get; init; }

    public bool Pinned { get; set; }

    /// <summary>Engineering ports (IEntityWithPorts); null = none.</summary>
    public List<FakePort>? Ports { get; init; }

    /// <summary>Roof edges (IRoofSlopes); null = not a roof.</summary>
    public List<FakeRoofEdge>? RoofEdges { get; init; }

    public double? Elevation { get; init; }

    public string? Mark { get; init; }

    public Dictionary<Guid, FakeProperty> Properties { get; } = new();

    public Dictionary<Guid, FakeParameter> Parameters { get; } = new();

    public Dictionary<Guid, (QuantityType Type, double? Value)> Quantities { get; } = new();

    public int[] Dependents { get; init; } = Array.Empty<int>();

    public int? MaterialId { get; init; }
}

public sealed class FakeStyle
{
    public required int Id { get; init; }

    public Guid UniqueId { get; init; } = Guid.NewGuid();

    /// <summary>Style parameters; EntityName holds the style name.</summary>
    public Dictionary<Guid, FakeParameter> Parameters { get; } = new();

    public string Name => Parameters.TryGetValue(FakeModel.P("EntityName"), out var n) ? (string)(n.Value ?? string.Empty) : string.Empty;

    public static FakeStyle Make(int id, string name, params (string Parameter, double Value)[] lengths)
    {
        var style = new FakeStyle { Id = id };
        style.Parameters[FakeModel.P("EntityName")] = new FakeParameter
        {
            Name = "EntityName", ParameterType = ParameterType.ParameterType_String, ValueType = ParameterValueType.ParameterValueType_String, Value = name,
        };
        foreach (var (parameter, value) in lengths)
        {
            style.Parameters[FakeModel.P(parameter)] = new FakeParameter { Name = parameter, ParameterType = ParameterType.ParameterType_Length, Value = value };
        }

        return style;
    }
}

public sealed class FakePort
{
    public string Name { get; init; } = "Порт";

    public FlowDirectionType Flow { get; init; } = FlowDirectionType.FlowDirectionType_Inlet;

    public SystemCategory[] Categories { get; init; } = { SystemCategory.SystemCategory_DomesticColdWater };

    public int? ConnectedRouteId { get; set; }

    public Point3D Origin { get; init; }

    public double NominalDiameter { get; init; } = 20;
}

public sealed class FakeRoofEdge
{
    public RoofEdgeShape Shape { get; set; } = RoofEdgeShape.RoofEdgeShape_SingleSlope;

    public double Angle { get; set; } = 30;

    public double Level { get; set; }

    public double Overhang { get; set; } = 500;
}

public sealed class FakePropertyDefinition
{
    public required string Name { get; init; }

    public required PropertyType Type { get; init; }

    public string[] EnumItems { get; set; } = Array.Empty<string>();
}

/// <summary>
/// A small fake Renga project. Mirrors documented API rules that matter for the bridge:
/// changes are allowed only between IOperation.Start and Apply, Rollback undoes them,
/// a second operation cannot start while one is active, and dimensioned values must be
/// read/written with the unit the bridge promises (mm, m², m³, kg, degrees).
/// </summary>
public sealed class FakeModel
{
    public List<FakeElement> Elements { get; } = new();

    public Dictionary<Guid, FakePropertyDefinition> PropertyDefinitions { get; } = new();

    public HashSet<(Guid Property, Guid Type)> Assignments { get; } = new();

    public Dictionary<(Guid Property, Guid Type), string> Expressions { get; } = new();

    public Dictionary<int, (string Name, double Density)> Materials { get; } = new();

    public bool HasProject { get; set; } = true;

    public bool ExternalOperationActive { get; set; }

    public bool OperationActive { get; private set; }

    public int AppliedOperations { get; private set; }

    public int RolledBackOperations { get; private set; }

    public List<string> Journal { get; } = new();

    public int[] Selection { get; set; } = Array.Empty<int>();

    public string? FilePath { get; set; } = @"C:\Projects\Test.rnp";

    public int SaveResult { get; set; }

    /// <summary>IApplication.LastError (null = HasLastError is false).</summary>
    public string? LastError { get; set; }

    /// <summary>Result code returned by IProject.ExportToIfc2 (0 = success, the file is then written).</summary>
    public int IfcExportResult { get; set; }

    /// <summary>Settings put on the IIfcExportSettings passed to the last ExportToIfc2 call.</summary>
    public Dictionary<string, object?>? LastIfcExportSettings { get; private set; }

    public int NextId { get; set; } = 1000;

    /// <summary>IModel.GetBoundingBox; null makes the call fail like an unsupported member.</summary>
    public Cube? BoundingBox { get; set; }

    public Guid ModelId { get; } = Guid.NewGuid();

    /// <summary>false: IProject.CreateOperationWithUndo fails, as if the API were missing.</summary>
    public bool SupportsUndoOperations { get; set; } = true;

    /// <summary>Applied operations that were created with undo history.</summary>
    public int UndoSteps { get; private set; }

    private bool currentOperationHasUndo;

    /// <summary>Style collections (DoorStyles, WindowStyles...) by key.</summary>
    public Dictionary<string, List<FakeStyle>> Styles { get; } = new(StringComparer.Ordinal);

    /// <summary>false: IEntityCollection.Create returns null.</summary>
    public bool StyleCreationWorks { get; set; } = true;

    /// <summary>false: the engineering connector returns without creating anything (as Renga does on a mismatch).</summary>
    public bool ConnectorCreatesObjects { get; set; } = true;

    /// <summary>Calls made to IEngineeringObjectConnector.Create*SystemConnection: (method, sourceId, sourcePort, targetId, targetPort, category).</summary>
    public List<(string Method, int SourceId, int SourcePort, int TargetId, int TargetPort, int Category)> ConnectorCalls { get; } = new();

    /// <summary>Settings put on the last connection parameter object.</summary>
    public List<string> ConnectorSettings { get; } = new();

    /// <summary>Number of vertex reads through IGrid.GetVertexComponents.</summary>
    public int VertexReads { get; private set; }

    private readonly List<Action> undo = new();

    public static Guid T(string sdkTypeName) => RengaSdkConstants.EntityTypes[sdkTypeName];

    public static Guid Q(string sdkQuantityName) => RengaSdkConstants.Quantities[sdkQuantityName];

    public static Guid P(string sdkParameterName) => RengaSdkConstants.Parameters[sdkParameterName];

    public FakeElement Add(FakeElement e)
    {
        Elements.Add(e);
        return e;
    }

    public Guid RegisterProperty(string name, PropertyType type, params string[] assignToTypes)
    {
        var id = Guid.NewGuid();
        PropertyDefinitions[id] = new FakePropertyDefinition { Name = name, Type = type };
        foreach (var t in assignToTypes)
        {
            Assignments.Add((id, T(t)));
        }

        return id;
    }

    public IApplicationProvider Provider() => new FakeProvider(this);

    public RequestContext Context(string paramsJson = "{}", CancellationToken ct = default)
    {
        using var doc = JsonDocument.Parse(paramsJson);
        return new RequestContext(new Params(doc.RootElement.Clone()), new BridgeOptions(), Provider(), ct);
    }

    private void Modify(string description, Action undoAction)
    {
        if (!OperationActive)
        {
            throw new BridgeException(ErrorCodes.ComError, "Fake Renga: objects can only be modified between IOperation.Start and Apply.");
        }

        Journal.Add(description);
        undo.Add(undoAction);
    }

    private static void RequireUnit(object? actual, int expected, string what)
    {
        if (actual is not int u || u != expected)
        {
            throw new AssertionException($"{what} must be called with unit {expected}, got {actual}.");
        }
    }

    internal IComObject BuildApplication()
    {
        var project = BuildProject();
        var app = new FakeComObject(A.IApplication.InterfaceName)
            .On(A.IApplication.HasProject, _ => HasProject)
            .On(A.IApplication.Project, _ => HasProject ? project : null)
            .Value(A.IApplication.ProductName, "Renga Professional (fake)")
            .Value(A.IApplication.VersionS, "9.3.32980")
            .Value(A.IApplication.GetCurrentLocale, "ru-RU")
            .Value(A.IApplication.Visible, true)
            .Value(A.IApplication.Enabled, true)
            .Value(A.IApplication.ConnectedToServer, false)
            .On(A.IApplication.HasLastError, _ => LastError is not null)
            .On(A.IApplication.LastError, _ => LastError ?? string.Empty)
            .On(A.IApplication.CreateIfcExportSettings, _ => BuildIfcExportSettings())
            .On(A.IApplication.Math, _ => BuildMath())
            .On(A.IApplication.Selection, _ => new FakeComObject(A.ISelection.InterfaceName).On(A.ISelection.GetSelectedObjects, _ => Selection));
        return app;
    }

    private IComObject BuildProject()
    {
        var model = BuildModel();
        var pm = BuildPropertyManager();
        var project = new FakeComObject(A.IProject.InterfaceName)
            .Value(A.IProject.Model, model)
            .On(A.IProject.DataExporter, _ => BuildDataExporter())
            .On(A.IProject.EngineeringObjectConnector, _ => BuildConnector())
            .Value(A.IProject.PropertyManager, pm)
            .On(A.IProject.HasActiveOperation, _ => OperationActive || ExternalOperationActive)
            .On(A.IProject.CreateOperation, _ => BuildOperation(withUndo: false))
            .On(A.IProject.CreateOperationWithUndo, a =>
            {
                if (!SupportsUndoOperations)
                {
                    throw new BridgeException(ErrorCodes.ComError, "Fake Renga: CreateOperationWithUndo failed.");
                }

                if ((Guid)a[0]! != ModelId)
                {
                    throw new AssertionException("CreateOperationWithUndo must receive IModel.Id.");
                }

                return BuildOperation(withUndo: true);
            })
            .On(A.IProject.GetUndoStack, a => new FakeComObject(A.IUndoStack.InterfaceName).On(A.IUndoStack.HasUndo, _ => UndoSteps > 0))
            .On(A.IProject.HasFile, _ => FilePath is not null)
            .On(A.IProject.FilePath, _ => FilePath ?? string.Empty)
            .Value(A.IProject.ProjectType, (int)ProjectType.ProjectType_Project)
            .On(A.IProject.HasUnsavedChanges, _ => AppliedOperations > 0)
            .Value(A.IProject.Shared, false)
            .Value(A.IProject.ProjectInfo, null)
            .Value(A.IProject.BuildingInfo, null)
            .Value(A.IProject.SiteInfo, null)
            .On(A.IProject.Save, _ => SaveResult)
            .On(A.IProject.ExportToIfc2, a => ExportIfc((string)a[0]!, (bool)a[1]!, a[2]))
            .On(A.IProject.MaterialManager, _ => new FakeComObject(A.IMaterialManager.InterfaceName)
                .On(A.IMaterialManager.GetMaterial, a => Materials.TryGetValue((int)a[0]!, out var m)
                    ? new FakeComObject(A.IMaterial.InterfaceName)
                        .Value(A.IMaterial.Id, (int)a[0]!).Value(A.IMaterial.Name, m.Name).Value(A.IMaterial.Density, m.Density)
                    : null));
        foreach (var (key, member) in Services.Catalog.StyleCollections)
        {
            project.On(member, _ => Styles.TryGetValue(key, out var list) ? BuildStyleCollection(list) : null);
        }

        return project;
    }

    private FakeComObject BuildIfcExportSettings()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        var settings = new FakeComObject(A.IIfcExportSettings.InterfaceName);
        foreach (var member in new[]
        {
            A.IIfcExportSettings.Put_Version, A.IIfcExportSettings.Put_ParameterMappingFilePath, A.IIfcExportSettings.Put_TypeMappingFilePath,
            A.IIfcExportSettings.Put_LayerMappingFilePath, A.IIfcExportSettings.Put_ApproximateCurves, A.IIfcExportSettings.Put_VoidsAsReference,
            A.IIfcExportSettings.Put_SplitObjectsWithLayeredMaterialIntoParts, A.IIfcExportSettings.Put_GeometricRepresentationWithoutCutting,
        })
        {
            settings.On(member, a => values[member.Name] = a[0]);
        }

        settings.On(A.IIfcExportSettings.Version, _ => values.GetValueOrDefault("Version"));
        ifcSettings[settings] = values;
        return settings;
    }

    private readonly Dictionary<FakeComObject, Dictionary<string, object?>> ifcSettings = new();

    private int ExportIfc(string path, bool overwrite, object? settings)
    {
        if (settings is not FakeComObject f || !ifcSettings.TryGetValue(f, out var values))
        {
            throw new AssertionException("ExportToIfc2 must receive the IIfcExportSettings created by IApplication.CreateIfcExportSettings.");
        }

        LastIfcExportSettings = new Dictionary<string, object?>(values, StringComparer.Ordinal);
        if (IfcExportResult != 0)
        {
            return IfcExportResult;
        }

        // Documented: with overwrite = VARIANT_FALSE an existing file makes the call return a failure code.
        if (File.Exists(path) && !overwrite)
        {
            return 1;
        }

        File.WriteAllText(path, "ISO-10303-21;\nEND-ISO-10303-21;\n");
        return 0;
    }

    private IComObject BuildOperation(bool withUndo)
    {
        var op = new FakeComObject(A.IOperation.InterfaceName);
        currentOperationHasUndo = withUndo;
        op.On(A.IOperation.Start, _ =>
        {
            if (OperationActive || ExternalOperationActive)
            {
                throw new BridgeException(ErrorCodes.ComError, "Fake Renga: an operation is already active.");
            }

            OperationActive = true;
            undo.Clear();
            return null;
        });
        op.On(A.IOperation.Apply, _ =>
        {
            if (!OperationActive)
            {
                throw new BridgeException(ErrorCodes.ComError, "Fake Renga: Apply without an active operation.");
            }

            OperationActive = false;
            AppliedOperations++;
            if (currentOperationHasUndo)
            {
                UndoSteps++;
            }
            undo.Clear();
            return null;
        });
        op.On(A.IOperation.Rollback, _ =>
        {
            if (!OperationActive)
            {
                throw new BridgeException(ErrorCodes.ComError, "Fake Renga: Rollback without an active operation.");
            }

            for (var i = undo.Count - 1; i >= 0; i--)
            {
                undo[i]();
            }

            undo.Clear();
            OperationActive = false;
            RolledBackOperations++;
            Journal.Add("rollback");
            return null;
        });
        return op;
    }

    private IComObject BuildModel()
    {
        // Like Renga 9.3, IModel.GetObjects returns a snapshot: objects created or deleted later are not seen
        // through a collection fetched before the change.
        FakeComObject Snapshot()
        {
            var snapshot = Elements.ToList();
            return new FakeComObject(A.IModelObjectCollection.InterfaceName)
                .On(A.IModelObjectCollection.GetIds, _ => snapshot.Select(e => e.Id).ToArray())
                .On(A.IModelObjectCollection.Count, _ => snapshot.Count)
                .On(A.IModelObjectCollection.GetById, a => snapshot.FirstOrDefault(e => e.Id == (int)a[0]!) is { } e ? BuildObject(e) : null);
        }

        var model = new FakeComObject(A.IModel.InterfaceName)
            .On(A.IModel.GetObjects, _ => Snapshot())
            .On(A.IModel.Id, _ => ModelId)
            .On(A.IModel.GetIdFromUniqueIdS, a => Elements.FirstOrDefault(e => e.UniqueId == SdkGuid((string)a[0]!))?.Id ?? 0)
            .On(A.IModel.DeleteObjectById, a =>
            {
                var id = (int)a[0]!;
                var e = Elements.First(x => x.Id == id);
                var removed = Elements.Where(x => x.Id == id || e.Dependents.Contains(x.Id)).ToList();
                Modify("delete " + id, () => Elements.AddRange(removed));
                Elements.RemoveAll(removed.Contains);
                return null;
            });
        model.On(A.IModel.GetBoundingBox, _ => BoundingBox ?? throw new BridgeException(ErrorCodes.ComError, "Fake Renga: no bounding box."));
        model.On(A.IModel.CreateNewEntityArgs, _ =>
        {
            var state = new Dictionary<string, object?>();
            var args = new FakeComObject(A.INewEntityArgs.InterfaceName);
            args.On(A.INewEntityArgs.Put_TypeIdS, v => state["type"] = v[0]);
            args.On(A.INewEntityArgs.Put_HostObjectId, v => state["host"] = v[0]);
            args.On(A.INewEntityArgs.Put_StyleId, v => state["style"] = v[0]);
            args.On(A.INewEntityArgs.TypeIdS, _ => state.GetValueOrDefault("type"));
            args.On(A.INewEntityArgs.HostObjectId, _ => state.GetValueOrDefault("host") ?? 0);
            args.On(A.INewEntityArgs.Put_Placement3D, v => state["placement"] = v[0]);
            createArgs[args] = state;
            return args;
        });
        model.On(A.IModel.CreateObject, a =>
        {
            var args = (FakeComObject)a[0]!;
            var typeS = (string)args.Invoke(A.INewEntityArgs.TypeIdS)!;
            var typeName = Services.Catalog.TypeName(typeS);
            var host = (int)args.Invoke(A.INewEntityArgs.HostObjectId)!;
            var hostElement = Elements.FirstOrDefault(x => x.Id == host);
            var levelId = hostElement?.Type == "Level" ? host : hostElement?.LevelId;
            var onLevel = levelId is not null;
            double[][] matrix = new[] { new[] { 1.0, 0, 0, 0 }, new[] { 0, 1.0, 0, 0 }, new[] { 0, 0, 1.0, 0 }, new[] { 0, 0, 0, 1.0 } };
            if (createArgs[args].GetValueOrDefault("placement") is Placement3D pl)
            {
                // Renga 9.3: INewEntityArgs.Placement3D z is relative to the level, like the ILevelObject placement.
                var y = new Vector3D((pl.ZAxis.Y * pl.XAxis.Z) - (pl.ZAxis.Z * pl.XAxis.Y), (pl.ZAxis.Z * pl.XAxis.X) - (pl.ZAxis.X * pl.XAxis.Z), (pl.ZAxis.X * pl.XAxis.Y) - (pl.ZAxis.Y * pl.XAxis.X));
                matrix = new[]
                {
                    new[] { pl.XAxis.X, pl.XAxis.Y, pl.XAxis.Z, 0 }, new[] { y.X, y.Y, y.Z, 0 }, new[] { pl.ZAxis.X, pl.ZAxis.Y, pl.ZAxis.Z, 0 },
                    new[] { pl.Origin.X, pl.Origin.Y, pl.Origin.Z, 1 },
                };
            }
            var e = new FakeElement
            {
                Id = NextId++,
                Type = typeName,
                Name = typeName,
                LevelId = levelId,
                PlacementMatrix = onLevel ? matrix : null,
                Baseline = typeName == "Wall" ? (new Point2D(0, 0), new Point2D(5000, 0)) : null,
                // Contour objects get a default rectangle, 3D linear objects a default line, like Renga's defaults.
                Path = typeName is "Floor" or "Roof" or "Room" or "Ramp" or "Stair" or "Opening" or "Plate" or "Hatch"
                    ? (new List<Point2D> { new(0, 0), new(1000, 0), new(1000, 1000), new(0, 1000) }, true)
                    : null,
                Line3D = typeName is "Beam" or "Line3D" ? (new Point3D(0, 0, 0), new Point3D(3000, 0, 0)) : null,
            };
            if (Services.Catalog.TypeStyles.TryGetValue(typeName, out var styleInfo))
            {
                e.Parameters[P(styleInfo.Parameter)] = new FakeParameter
                {
                    Name = styleInfo.Parameter, ParameterType = ParameterType.ParameterType_IntID, ValueType = ParameterValueType.ParameterValueType_Int,
                    Value = createArgs[args].GetValueOrDefault("style") ?? 0,
                };
            }

            Modify("create " + typeName, () => Elements.Remove(e));
            Elements.Add(e);
            return BuildObject(e);
        });
        return model;
    }

    private IComObject BuildObject(FakeElement e)
    {
        var obj = new FakeComObject(A.IModelObject.InterfaceName)
            .Value(A.IModelObject.Id, e.Id)
            .On(A.IModelObject.Name, _ => e.Name)
            .Value(A.IModelObject.ObjectTypeS, "{" + T(e.Type).ToString().ToUpperInvariant() + "}")
            .Value(A.IModelObject.UniqueIdS, e.UniqueId.ToString("B"))
            .On(A.IModelObject.Pinned, _ => e.Pinned)
            .On(A.IModelObject.GetProperties, _ => BuildPropertyContainer(e))
            .On(A.IModelObject.GetParameters, _ => BuildParameterContainer(e))
            .On(A.IModelObject.GetQuantities, _ => BuildQuantityContainer(e));
        if (e.LevelId is int levelId)
        {
            obj.Supports(A.ILevelObject.InterfaceName, () => new FakeComObject(A.ILevelObject.InterfaceName)
                .Value(A.ILevelObject.LevelId, levelId)
                .On(A.ILevelObject.VerticalOffset, _ => e.VerticalOffset)
                .On(A.ILevelObject.PlacementElevation, _ => e.PlacementElevation)
                // ILevelObject reference: elevation above level = placement elevation + vertical offset.
                .On(A.ILevelObject.ElevationAboveLevel, _ => e.PlacementElevation + e.VerticalOffset)
                .On(A.ILevelObject.GetPlacement, _ => e.PlacementMatrix is null ? null : BuildPlacement(e.PlacementMatrix))
                .On(A.ILevelObject.SetPlacement, a =>
                {
                    if (e.Type is "Door" or "Window")
                    {
                        return null; // Renga 9.3 ignores SetPlacement for dependent objects
                    }

                    var matrix = placements[(FakeComObject)a[0]!];
                    var old = e.PlacementMatrix;
                    Modify("place " + e.Id, () => e.PlacementMatrix = old);
                    e.PlacementMatrix = matrix.Select(r => r.ToArray()).ToArray();
                    return null;
                }));
        }

        if (e.Baseline is not null || e.Path is not null)
        {
            obj.Supports(A.IBaseline2DObject.InterfaceName, () => new FakeComObject(A.IBaseline2DObject.InterfaceName)
                .On(A.IBaseline2DObject.GetBaseline, _ => e.Path is { } path
                    ? BuildPolyCurve(path.Points, path.Closed)
                    : BuildCurve(e.Baseline!.Value.Start, e.Baseline.Value.End, e.BaselineType))
                .On(A.IBaseline2DObject.SetBaseline, a =>
                {
                    var (points, closed) = curves[(FakeComObject)a[0]!];
                    if (e.Type == "Wall" && (closed || points.Count > 2))
                    {
                        return null; // Renga 9.3 ignored a composite baseline for a wall
                    }

                    var old = (e.Baseline, e.Path);
                    Modify("baseline " + e.Id, () => (e.Baseline, e.Path) = old);
                    if (points.Count == 2 && !closed)
                    {
                        e.Baseline = (points[0], points[1]);
                        e.Path = null;
                    }
                    else
                    {
                        e.Path = (points.ToList(), closed);
                    }

                    return null;
                }));
        }

        if (e.Line3D is not null)
        {
            obj.Supports(A.IBaseline3DObject.InterfaceName, () => new FakeComObject(A.IBaseline3DObject.InterfaceName)
                .On(A.IBaseline3DObject.GetBaseline, _ => BuildCurve3D(e.Line3D!.Value.Start, e.Line3D.Value.End))
                .On(A.IBaseline3DObject.SetBaseline, a =>
                {
                    var line = curves3D[(FakeComObject)a[0]!];
                    var old = e.Line3D;
                    Modify("baseline3d " + e.Id, () => e.Line3D = old);
                    e.Line3D = line;
                    return null;
                }));
        }

        if (e.Type == "Level")
        {
            obj.Supports(A.ILevel.InterfaceName, () => new FakeComObject(A.ILevel.InterfaceName)
                .Value(A.ILevel.LevelName, e.Name)
                .Value(A.ILevel.Elevation, e.Elevation ?? 0.0));
        }

        if (e.Ports is not null)
        {
            obj.Supports(A.IEntityWithPorts.InterfaceName, () => new FakeComObject(A.IEntityWithPorts.InterfaceName)
                .On(A.IEntityWithPorts.Count, _ => e.Ports.Count)
                .On(A.IEntityWithPorts.GetByIndex, a => BuildPort(e.Ports[(int)a[0]!])));
        }

        if (e.RoofEdges is not null)
        {
            obj.Supports(A.IRoofSlopes.InterfaceName, () => new FakeComObject(A.IRoofSlopes.InterfaceName)
                .On(A.IRoofSlopes.Count, _ => e.RoofEdges.Count)
                .On(A.IRoofSlopes.GetRoofEdgeShape, a => (int)e.RoofEdges[(int)a[0]!].Shape)
                .On(A.IRoofSlopes.GetSlopeAngle, a => e.RoofEdges[(int)a[0]!].Angle)
                .On(A.IRoofSlopes.GetSlopeLevel, a => e.RoofEdges[(int)a[0]!].Level)
                .On(A.IRoofSlopes.GetOverhang, a => e.RoofEdges[(int)a[0]!].Overhang)
                .On(A.IRoofSlopes.SetRoofEdgeShape, a => SetEdge(e, (int)a[0]!, x => x.Shape = (RoofEdgeShape)(int)a[1]!))
                .On(A.IRoofSlopes.SetSlopeAngle, a => SetEdge(e, (int)a[0]!, x => x.Angle = (double)a[1]!))
                .On(A.IRoofSlopes.SetSlopeLevel, a => SetEdge(e, (int)a[0]!, x => x.Level = (double)a[1]!))
                .On(A.IRoofSlopes.SetOverhang, a => SetEdge(e, (int)a[0]!, x => x.Overhang = (double)a[1]!)));
        }

        if (e.Type == "Door")
        {
            obj.Supports(A.IDoorParams.InterfaceName, () => new FakeComObject(A.IDoorParams.InterfaceName));
        }

        if (e.Type == "Window")
        {
            obj.Supports(A.IWindowParams.InterfaceName, () => new FakeComObject(A.IWindowParams.InterfaceName));
        }

        if (e.Mark is not null)
        {
            obj.Supports(A.IObjectWithMark.InterfaceName, () => new FakeComObject(A.IObjectWithMark.InterfaceName).Value(A.IObjectWithMark.Mark, e.Mark));
        }

        if (e.MaterialId is int mid)
        {
            obj.Supports(A.IObjectWithMaterial.InterfaceName, () => new FakeComObject(A.IObjectWithMaterial.InterfaceName)
                .Value(A.IObjectWithMaterial.HasMaterial, mid > 0)
                .Value(A.IObjectWithMaterial.MaterialId, mid));
        }

        if (e.Dependents.Length > 0)
        {
            obj.Supports(A.IHostObject.InterfaceName, () => new FakeComObject(A.IHostObject.InterfaceName).Value(A.IHostObject.GetDependentObjectIds, e.Dependents));
        }

        return obj;
    }

    private IComObject BuildPropertyContainer(FakeElement e)
    {
        Dictionary<Guid, FakeProperty> Visible()
        {
            // Values for registered properties assigned to the element's type.
            foreach (var (prop, type) in Assignments.Where(x => x.Type == T(e.Type)))
            {
                if (!e.Properties.ContainsKey(prop) && PropertyDefinitions.TryGetValue(prop, out var def))
                {
                    e.Properties[prop] = new FakeProperty { Type = def.Type };
                }
            }

            return e.Properties;
        }

        return new FakeComObject(A.IPropertyContainer.InterfaceName)
            .On(A.IPropertyContainer.GetIds, _ => GuidCollection(Visible().Keys.ToList()))
            .On(A.IPropertyContainer.ContainsS, a => Visible().ContainsKey(SdkGuid((string)a[0]!)))
            .On(A.IPropertyContainer.GetS, a => Visible().TryGetValue(SdkGuid((string)a[0]!), out var p) ? BuildProperty(SdkGuid((string)a[0]!), p) : null);
    }

    private IComObject BuildProperty(Guid id, FakeProperty p)
    {
        var name = PropertyDefinitions.TryGetValue(id, out var def) ? def.Name : "prop-" + id.ToString("N")[..6];
        var o = new FakeComObject(A.IProperty.InterfaceName)
            .Value(A.IProperty.IdS, id.ToString("B"))
            .Value(A.IProperty.Name, name)
            .Value(A.IProperty.Type, (int)p.Type)
            .On(A.IProperty.HasValue, _ => p.Value is not null)
            .On(A.IProperty.ResetValue, _ =>
            {
                var old = p.Value;
                Modify($"reset {name}", () => p.Value = old);
                p.Value = null;
                return null;
            });

        void Setter(ComMember m, int? unit)
        {
            o.On(m, a =>
            {
                if (unit is int u)
                {
                    RequireUnit(a[1], u, m.Name);
                }

                if (p.FailOnSet)
                {
                    throw new BridgeException(ErrorCodes.ComError, "Fake Renga rejected the value.");
                }

                var old = p.Value;
                Modify($"set {name}={a[0]}", () => p.Value = old);
                p.Value = a[0];
                return null;
            });
        }

        o.On(A.IProperty.GetStringValue, _ => p.Value)
            .On(A.IProperty.GetDoubleValue, _ => p.Value)
            .On(A.IProperty.GetIntegerValue, _ => p.Value)
            .On(A.IProperty.GetBooleanValue, _ => p.Value)
            .On(A.IProperty.GetEnumerationValue, _ => p.Value)
            .On(A.IProperty.GetLogicalValue, _ => p.Value)
            .On(A.IProperty.GetLengthValue, a => { RequireUnit(a[0], (int)LengthUnit.LengthUnit_Millimeters, "GetLengthValue"); return p.Value; })
            .On(A.IProperty.GetAreaValue, a => { RequireUnit(a[0], (int)AreaUnit.AreaUnit_Meters2, "GetAreaValue"); return p.Value; })
            .On(A.IProperty.GetVolumeValue, a => { RequireUnit(a[0], (int)VolumeUnit.VolumeUnit_Meters3, "GetVolumeValue"); return p.Value; })
            .On(A.IProperty.GetMassValue, a => { RequireUnit(a[0], (int)MassUnit.MassUnit_Kilograms, "GetMassValue"); return p.Value; })
            .On(A.IProperty.GetAngleValue, a => { RequireUnit(a[0], (int)AngleUnit.AngleUnit_Degrees, "GetAngleValue"); return p.Value; });
        Setter(A.IProperty.SetStringValue, null);
        Setter(A.IProperty.SetDoubleValue, null);
        Setter(A.IProperty.SetIntegerValue, null);
        Setter(A.IProperty.SetBooleanValue, null);
        Setter(A.IProperty.SetEnumerationValue, null);
        Setter(A.IProperty.SetLogicalValue, null);
        Setter(A.IProperty.SetLengthValue, (int)LengthUnit.LengthUnit_Millimeters);
        Setter(A.IProperty.SetAreaValue, (int)AreaUnit.AreaUnit_Meters2);
        Setter(A.IProperty.SetVolumeValue, (int)VolumeUnit.VolumeUnit_Meters3);
        Setter(A.IProperty.SetMassValue, (int)MassUnit.MassUnit_Kilograms);
        Setter(A.IProperty.SetAngleValue, (int)AngleUnit.AngleUnit_Degrees);
        return o;
    }

    private FakeComObject BuildStyleCollection(List<FakeStyle> list)
    {
        FakeComObject Entity(FakeStyle st) => new FakeComObject(A.IEntity.InterfaceName)
            .Value(A.IEntity.Id, st.Id)
            .On(A.IEntity.Name, _ => st.Name)
            .Value(A.IEntity.UniqueIdS, st.UniqueId.ToString("B"))
            .Value(A.IEntity.TypeIdS, Guid.Empty.ToString("B"))
            .Supports(A.IParameterContainer.InterfaceName, () => BuildParameterContainer(st.Parameters));

        return new FakeComObject(A.IEntityCollection.InterfaceName)
            .On(A.IEntityCollection.GetIds, _ => list.Select(x => x.Id).ToArray())
            .On(A.IEntityCollection.Count, _ => list.Count)
            .On(A.IEntityCollection.Contains, a => list.Any(x => x.Id == (int)a[0]!))
            .On(A.IEntityCollection.GetById, a => list.FirstOrDefault(x => x.Id == (int)a[0]!) is { } st ? Entity(st) : null)
            .On(A.IEntityCollection.CreateNewEntityArgs, _ =>
            {
                var state = new Dictionary<string, object?>();
                var a = new FakeComObject(A.INewEntityArgs.InterfaceName)
                    .On(A.INewEntityArgs.Put_TypeIdS, v => state["type"] = v[0])
                    .On(A.INewEntityArgs.Put_CategoryId, v => state["category"] = v[0])
                    .On(A.INewEntityArgs.TypeIdS, _ => state.GetValueOrDefault("type") ?? string.Empty);
                return a;
            })
            .On(A.IEntityCollection.Create, a =>
            {
                // Renga 9.3 returned null when the style entity type was not set in the arguments.
                if (!StyleCreationWorks || string.IsNullOrEmpty((string?)((FakeComObject)a[0]!).Invoke(A.INewEntityArgs.TypeIdS)))
                {
                    return null;
                }

                var template = list.FirstOrDefault();
                var st = FakeStyle.Make(NextId++, "Новый стиль");
                foreach (var (id, p) in template?.Parameters ?? new())
                {
                    if (!st.Parameters.ContainsKey(id))
                    {
                        st.Parameters[id] = new FakeParameter { Name = p.Name, ParameterType = p.ParameterType, ValueType = p.ValueType, Value = 0.0 };
                    }
                }

                Modify("create style", () => list.Remove(st));
                list.Add(st);
                return Entity(st);
            });
    }

    private IComObject BuildParameterContainer(FakeElement e) => BuildParameterContainer(e.Parameters);

    private IComObject BuildParameterContainer(Dictionary<Guid, FakeParameter> parameters) =>
        new FakeComObject(A.IParameterContainer.InterfaceName)
            .On(A.IParameterContainer.GetIds, _ => GuidCollection(parameters.Keys.ToList()))
            .On(A.IParameterContainer.ContainsS, a => parameters.ContainsKey(SdkGuid((string)a[0]!)))
            .On(A.IParameterContainer.GetS, a => parameters.TryGetValue(SdkGuid((string)a[0]!), out var p) ? BuildParameter(SdkGuid((string)a[0]!), p) : null);

    private IComObject BuildParameter(Guid id, FakeParameter p)
    {
        var definition = new FakeComObject(A.IParameterDefinition.InterfaceName)
            .Value(A.IParameterDefinition.Name, p.Name)
            .Value(A.IParameterDefinition.Text, p.Text ?? p.Name)
            .Value(A.IParameterDefinition.GroupText, "Group")
            .Value(A.IParameterDefinition.ParameterType, (int)p.ParameterType)
            .Value(A.IParameterDefinition.EnumerationItemTexts, new[] { "Нет", "Снаружи", "Изнутри", "Изнутри и снаружи" });
        var o = new FakeComObject(A.IParameter.InterfaceName)
            .Value(A.IParameter.IdS, id.ToString("D").ToUpperInvariant())
            .Value(A.IParameter.Definition, definition)
            .Value(A.IParameter.ValueType, (int)p.ValueType)
            .On(A.IParameter.HasValue, _ => p.Value is not null)
            .Value(A.IParameter.IsReadOnly, p.ReadOnly)
            .On(A.IParameter.GetBoolValue, _ => p.Value)
            .On(A.IParameter.GetIntValue, _ => p.Value)
            .On(A.IParameter.GetDoubleValue, _ => p.Value)
            .On(A.IParameter.GetStringValue, _ => p.Value);
        foreach (var setter in new[] { A.IParameter.SetBoolValue, A.IParameter.SetIntValue, A.IParameter.SetDoubleValue, A.IParameter.SetStringValue })
        {
            o.On(setter, a =>
            {
                var old = p.Value;
                Modify($"param {p.Name}={a[0]}", () => p.Value = old);
                p.Value = a[0];
                return null;
            });
        }

        return o;
    }

    private static IComObject BuildQuantityContainer(FakeElement e) =>
        new FakeComObject(A.IQuantityContainer.InterfaceName)
            .On(A.IQuantityContainer.GetS, a =>
            {
                var id = SdkGuid((string)a[0]!);
                if (!e.Quantities.TryGetValue(id, out var q))
                {
                    return null;
                }

                var o = new FakeComObject(A.IQuantity.InterfaceName)
                    .Value(A.IQuantity.Type, (int)(q.Value is null ? QuantityType.QuantityType_Unknown : q.Type))
                    .Value(A.IQuantity.HasValue, q.Value is not null)
                    .Value(A.IQuantity.Name, "q")
                    .On(A.IQuantity.AsCount, _ => (int)q.Value!.Value)
                    .On(A.IQuantity.AsLength, x => { RequireUnit(x[0], (int)LengthUnit.LengthUnit_Millimeters, "AsLength"); return q.Value; })
                    .On(A.IQuantity.AsArea, x => { RequireUnit(x[0], (int)AreaUnit.AreaUnit_Meters2, "AsArea"); return q.Value; })
                    .On(A.IQuantity.AsVolume, x => { RequireUnit(x[0], (int)VolumeUnit.VolumeUnit_Meters3, "AsVolume"); return q.Value; })
                    .On(A.IQuantity.AsMass, x => { RequireUnit(x[0], (int)MassUnit.MassUnit_Kilograms, "AsMass"); return q.Value; })
                    .On(A.IQuantity.AsAngle, x => { RequireUnit(x[0], (int)AngleUnit.AngleUnit_Degrees, "AsAngle"); return q.Value; })
                    .On(A.IQuantity.AsElevation, x => { RequireUnit(x[0], (int)LengthUnit.LengthUnit_Millimeters, "AsElevation"); return q.Value; });
                return o;
            });

    private IComObject BuildPropertyManager()
    {
        var pm = new FakeComObject(A.IPropertyManager.InterfaceName);
        pm.On(A.IPropertyManager.PropertyCount, _ => PropertyDefinitions.Count)
            .On(A.IPropertyManager.GetPropertyIdS, a => PropertyDefinitions.Keys.ElementAt((int)a[0]!).ToString("D"))
            .On(A.IPropertyManager.GetPropertyNameS, a => PropertyDefinitions[SdkGuid((string)a[0]!)].Name)
            .On(A.IPropertyManager.GetPropertyTypeS, a => (int)PropertyDefinitions[SdkGuid((string)a[0]!)].Type)
            .On(A.IPropertyManager.IsPropertyRegisteredS, a => PropertyDefinitions.ContainsKey(SdkGuid((string)a[0]!)))
            .On(A.IPropertyManager.IsPropertyAssignedToTypeS, a => Assignments.Contains((SdkGuid((string)a[0]!), SdkGuid((string)a[1]!))))
            .On(A.IPropertyManager.AssignPropertyToTypeS, a =>
            {
                var key = (SdkGuid((string)a[0]!), SdkGuid((string)a[1]!));
                Modify("assign " + key, () => Assignments.Remove(key));
                Assignments.Add(key);
                return null;
            })
            .On(A.IPropertyManager.GetExpressionS, a => Expressions.TryGetValue((SdkGuid((string)a[0]!), SdkGuid((string)a[1]!)), out var x) ? x : string.Empty)
            .On(A.IPropertyManager.GetPropertyDescription2S, a =>
            {
                if (!PropertyDefinitions.TryGetValue(SdkGuid((string)a[0]!), out var def))
                {
                    throw new BridgeException(ErrorCodes.ComError, "Fake Renga: property is not registered.");
                }

                return new FakeComObject(A.IPropertyDescription.InterfaceName).On(A.IPropertyDescription.GetEnumerationItems, _ => def.EnumItems);
            })
            .On(A.IPropertyManager.CreatePropertyDescription, a =>
            {
                var holder = new FakePropertyDefinition { Name = (string)a[0]!, Type = (PropertyType)(int)a[1]! };
                var desc = new FakeComObject(A.IPropertyDescription.InterfaceName);
                desc.On(A.IPropertyDescription.SetEnumerationItems, x => holder.EnumItems = (string[])x[0]!);
                desc.On(A.IPropertyDescription.Name, _ => holder.Name);
                pendingDescriptions[desc] = holder;
                return desc;
            })
            .On(A.IPropertyManager.RegisterPropertyS2, a =>
            {
                var id = SdkGuid((string)a[0]!);
                var holder = pendingDescriptions[(FakeComObject)a[1]!];
                Modify("register " + holder.Name, () => PropertyDefinitions.Remove(id));
                PropertyDefinitions[id] = holder;
                return null;
            });
        return pm;
    }

    private readonly Dictionary<FakeComObject, FakePropertyDefinition> pendingDescriptions = new();

    /// <summary>The bridge passes entity types braced and upper-case (as in the official sample); enforce it.</summary>
    private readonly Dictionary<FakeComObject, double[][]> placements = new();
    private readonly Dictionary<FakeComObject, Dictionary<string, object?>> createArgs = new();
    private readonly Dictionary<FakeComObject, (List<Point2D> Points, bool Closed)> curves = new();
    private readonly Dictionary<FakeComObject, (Point3D, Point3D)> curves3D = new();

    /// <summary>IPlacement3D over a row-vector matrix (translation in the last row, as verified on Renga 9.3).</summary>
    private FakeComObject BuildPlacement(double[][] matrix)
    {
        var m = matrix.Select(r => r.ToArray()).ToArray();
        var placement = new FakeComObject(A.IPlacement3D.InterfaceName)
            .Value(A.IPlacement3D.IsOrthogonal, true)
            .On(A.IPlacement3D.GetTransformFrom, _ => new FakeComObject(A.ITransform3D.InterfaceName)
                .On(A.ITransform3D.GetElement, a => m[(int)a[0]!][(int)a[1]!]))
            .On(A.IPlacement3D.Origin, _ => new Point3D(m[3][0], m[3][1], m[3][2]))
            .On(A.IPlacement3D.GetCopy, _ => BuildPlacement(m))
            .On(A.IPlacement3D.Move, a =>
            {
                var v = (Vector3D)a[0]!;
                m[3][0] += v.X;
                m[3][1] += v.Y;
                m[3][2] += v.Z;
                return null;
            });
        placements[placement] = m;
        return placement;
    }

    private FakeComObject BuildCurve(Point2D start, Point2D end, Curve2DType type)
    {
        var curve = new FakeComObject(A.ICurve2D.InterfaceName)
            .Value(A.ICurve2D.Curve2DType, (int)type)
            .Value(A.ICurve2D.GetBeginPoint, start)
            .Value(A.ICurve2D.GetEndPoint, end)
            .Value(A.ICurve2D.GetLength, Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2)))
            .Value(A.ICurve2D.IsClosed, false);
        curves[curve] = (new List<Point2D> { start, end }, false);
        return curve;
    }

    private FakeComObject BuildPolyCurve(IReadOnlyList<Point2D> points, bool closed)
    {
        var ends = closed ? points.Append(points[0]).ToList() : points.ToList();
        var length = ends.Zip(ends.Skip(1)).Sum(p => Math.Sqrt(Math.Pow(p.Second.X - p.First.X, 2) + Math.Pow(p.Second.Y - p.First.Y, 2)));
        var curve = new FakeComObject(A.ICurve2D.InterfaceName)
            .Value(A.ICurve2D.Curve2DType, (int)Curve2DType.Curve2DType_PolyCurve)
            .Value(A.ICurve2D.GetBeginPoint, points[0])
            .Value(A.ICurve2D.GetEndPoint, ends[^1])
            .Value(A.ICurve2D.GetLength, length)
            .Value(A.ICurve2D.IsClosed, closed);
        curves[curve] = (points.ToList(), closed);
        return curve;
    }

    private FakeComObject BuildCurve3D(Point3D start, Point3D end)
    {
        var curve = new FakeComObject(A.ICurve3D.InterfaceName)
            .Value(A.ICurve3D.Curve3DType, 1)
            .Value(A.ICurve3D.GetBeginPoint, start)
            .Value(A.ICurve3D.GetEndPoint, end)
            .Value(A.ICurve3D.GetLength, Math.Sqrt(Math.Pow(end.X - start.X, 2) + Math.Pow(end.Y - start.Y, 2) + Math.Pow(end.Z - start.Z, 2)));
        curves3D[curve] = (start, end);
        return curve;
    }

    private object? SetEdge(FakeElement e, int index, Action<FakeRoofEdge> change)
    {
        var edge = e.RoofEdges![index];
        var old = (edge.Shape, edge.Angle, edge.Level, edge.Overhang);
        Modify($"roof {e.Id} edge {index}", () => (edge.Shape, edge.Angle, edge.Level, edge.Overhang) = old);
        change(edge);
        return null;
    }

    private static FakeComObject BuildPort(FakePort port)
    {
        var pipeParams = new FakeComObject(A.IPortPipeParams.InterfaceName).Value(A.IPortPipeParams.NominalDiameter, port.NominalDiameter);
        var connection = new FakeComObject("IDispatch").Casts(A.IPortPipeParams.InterfaceName, () => pipeParams);
        return new FakeComObject(A.IPort.InterfaceName)
            .Value(A.IPort.Name, port.Name)
            .Value(A.IPort.FlowDirection, (int)port.Flow)
            .Value(A.IPort.PortRole, (int)PortRole.PortRole_EndPort)
            .Value(A.IPort.AvailableSystemCategories, port.Categories.Select(c => (int)c).ToArray())
            .On(A.IPort.HasConnectionWithRoute, _ => port.ConnectedRouteId is not null)
            .On(A.IPort.ConnectedRouteId, _ => port.ConnectedRouteId ?? 0)
            .Value(A.IPort.GlobalPlacement, new Placement3D(port.Origin, new Vector3D(1, 0, 0), new Vector3D(0, 0, 1)))
            .Value(A.IPort.PortConnectionParams, connection);
    }

    private FakeComObject BuildConnector()
    {
        FakeComObject Parameters(string iface, params ComMember[] members)
        {
            ConnectorSettings.Clear();
            var o = new FakeComObject(iface);
            foreach (var m in members)
            {
                o.On(m, a =>
                {
                    ConnectorSettings.Add(m.Name + "=" + string.Join(",", a));
                    return null;
                });
            }

            return o;
        }

        object? Connect(string method, object?[] a)
        {
            var (sid, sp, tid, tp, cat) = ((int)a[1]!, (int)a[2]!, (int)a[3]!, (int)a[4]!, (int)a[5]!);
            ConnectorCalls.Add((method, sid, sp, tid, tp, cat));
            if (!ConnectorCreatesObjects)
            {
                return null;
            }

            var route = new FakeElement { Id = NextId++, Type = "Route", Name = "Трасса" };
            var pipe = new FakeElement { Id = NextId++, Type = "Pipe", Name = "Труба" };
            var ends = new[] { (sid, sp), (tid, tp) }.Where(x => x.Item2 >= 0).Select(x => Elements.First(el => el.Id == x.Item1).Ports![x.Item2]).ToList();
            Modify("connect", () =>
            {
                Elements.Remove(route);
                Elements.Remove(pipe);
                ends.ForEach(port => port.ConnectedRouteId = null);
            });
            Elements.Add(route);
            Elements.Add(pipe);
            ends.ForEach(port => port.ConnectedRouteId = route.Id);
            return new FakeComObject("IDispatch");
        }

        return new FakeComObject(A.IEngineeringObjectConnector.InterfaceName)
            .On(A.IEngineeringObjectConnector.CreatePipeSystemConnectionParameters, _ => Parameters(A.IPipeSystemConnectionParameters.InterfaceName,
                A.IPipeSystemConnectionParameters.Put_HeightMagistral, A.IPipeSystemConnectionParameters.Put_HeightBranch,
                A.IPipeSystemConnectionParameters.Put_OffsetMagistral, A.IPipeSystemConnectionParameters.Put_OffsetBranch,
                A.IPipeSystemConnectionParameters.Put_ConsiderEnclosingStructuresMagistral, A.IPipeSystemConnectionParameters.Put_ConsiderEnclosingStructuresBranch,
                A.IPipeSystemConnectionParameters.AddPipeStyleMagistral, A.IPipeSystemConnectionParameters.AddPipeStyleBranch, A.IPipeSystemConnectionParameters.AddPipeFittingStyle))
            .On(A.IEngineeringObjectConnector.CreateElectricalSystemConnectionParameters, _ => Parameters(A.IElectricalSystemConnectionParameters.InterfaceName,
                A.IElectricalSystemConnectionParameters.Put_Height, A.IElectricalSystemConnectionParameters.Put_offset,
                A.IElectricalSystemConnectionParameters.Put_ConsiderEnclosingStructures, A.IElectricalSystemConnectionParameters.AddElectricalCircuitLineStyle))
            .On(A.IEngineeringObjectConnector.CreatePipeSystemConnection, a => Connect("pipe", a))
            .On(A.IEngineeringObjectConnector.CreateElectricalSystemConnection, a => Connect("electrical", a));
    }

    private FakeComObject BuildMath() =>
        new FakeComObject(A.IMath.InterfaceName)
            .On(A.IMath.CreateLineSegment2D, a => BuildCurve((Point2D)a[0]!, (Point2D)a[1]!, Curve2DType.Curve2DType_LineSegment))
            .On(A.IMath.CreateLineSegment3D, a => BuildCurve3D((Point3D)a[0]!, (Point3D)a[1]!))
            .On(A.IMath.CreateCompositeCurve2D, a =>
            {
                // Joins segments end to end; closed when the last segment ends at the first point (as in the SDK sample).
                var segments = ((IComObject[])a[0]!).Select(c => curves[(FakeComObject)c].Points).ToList();
                var points = new List<Point2D> { segments[0][0] };
                foreach (var seg in segments)
                {
                    if (seg[0] != points[^1])
                    {
                        throw new BridgeException(ErrorCodes.ComError, "Fake Renga: composite curve segments are not connected.");
                    }

                    points.Add(seg[1]);
                }

                var closed = points[^1] == points[0];
                if (closed)
                {
                    points.RemoveAt(points.Count - 1);
                }

                return BuildPolyCurve(points, closed);
            })
            .On(A.IMath.CreatePlacement3D, a =>
            {
                var o = (Point3D)a[0]!;
                var x = (Vector3D)a[1]!;
                var z = (Vector3D)a[2]!;
                var y = new Vector3D((z.Y * x.Z) - (z.Z * x.Y), (z.Z * x.X) - (z.X * x.Z), (z.X * x.Y) - (z.Y * x.X));
                return BuildPlacement(new[]
                {
                    new[] { x.X, x.Y, x.Z, 0 }, new[] { y.X, y.Y, y.Z, 0 }, new[] { z.X, z.Y, z.Z, 0 }, new[] { o.X, o.Y, o.Z, 1 },
                });
            });

    private FakeComObject BuildDataExporter()
    {
        var withMesh = Elements.Where(e => e.MeshVertices is not null).ToList();
        var collection = new FakeComObject(A.IExportedObject3DCollection.InterfaceName)
            .Value(A.IExportedObject3DCollection.Count, withMesh.Count)
            .On(A.IExportedObject3DCollection.Get, a =>
            {
                var e = withMesh[(int)a[0]!];
                var grid = new FakeComObject(A.IGrid.InterfaceName)
                    .Value(A.IGrid.VertexCount, e.MeshVertices!.Length)
                    .On(A.IGrid.GetVertexComponents, v =>
                    {
                        VertexReads++;
                        return e.MeshVertices[(int)v[0]!].ToArray();
                    });
                var mesh = new FakeComObject(A.IMesh.InterfaceName).Value(A.IMesh.GridCount, 1).Value(A.IMesh.GetGrid, grid);
                return new FakeComObject(A.IExportedObject3D.InterfaceName)
                    .Value(A.IExportedObject3D.ModelObjectId, e.Id)
                    .Value(A.IExportedObject3D.MeshCount, 1)
                    .Value(A.IExportedObject3D.GetMesh, mesh);
            });
        return new FakeComObject(A.IDataExporter.InterfaceName).Value(A.IDataExporter.GetObjects3D, collection);
    }

    /// <summary>
    /// GUID strings passed to Renga "*S" methods must use the format of the Renga SDK samples
    /// (SDK 2.50 CreateProperty.py and "How to use Renga API from dynamic languages"): braces, upper case.
    /// </summary>
    private static Guid SdkGuid(string s)
    {
        if (!(s.StartsWith('{') && s.EndsWith('}') && s == s.ToUpperInvariant()))
        {
            throw new AssertionException("GUID strings passed to *S methods must use the SDK format {XXXXXXXX-...}, got " + s);
        }

        return Guid.Parse(s);
    }

    private static FakeComObject GuidCollection(IReadOnlyList<Guid> ids) =>
        new FakeComObject(A.IGuidCollection.InterfaceName)
            .Value(A.IGuidCollection.Count, ids.Count)
            .On(A.IGuidCollection.GetS, a => ids[(int)a[0]!].ToString("B").ToUpperInvariant());

    private sealed class FakeProvider : IApplicationProvider
    {
        private readonly FakeModel model;

        public FakeProvider(FakeModel model)
        {
            this.model = model;
        }

        public IComObject GetApplication(ComScope scope) => model.BuildApplication();

        public ConnectionStatus GetStatus(bool connect) =>
            new(true, true, 4242, "2.50", new[] { new RengaInstanceInfo("!Renga Application, ver: 2.50, pid: 4242", "2.50", 4242) }, null);

        public void Reset()
        {
        }
    }
}
