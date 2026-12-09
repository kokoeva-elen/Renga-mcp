using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Errors;

namespace RengaMcp.Bridge.Com;

/// <summary>Native signature of a whitelisted record call (after <c>this</c>; every call returns HRESULT).</summary>
public enum RecordShape
{
    /// <summary><c>HRESULT f(Point2D* result)</c>.</summary>
    Point2DOut,

    /// <summary><c>HRESULT f(Point3D* result)</c>.</summary>
    Point3DOut,

    /// <summary><c>HRESULT f(Vector3D* result)</c>.</summary>
    Vector3DOut,

    /// <summary><c>HRESULT f(Cube* result)</c>.</summary>
    CubeOut,

    /// <summary><c>HRESULT f(int index, float* x, float* y, float* z)</c> → <c>float[3]</c>.</summary>
    IndexToThreeFloats,

    /// <summary><c>HRESULT f(Point2D a, Point2D b, IDispatch** result)</c>.</summary>
    TwoPoint2DToInterface,

    /// <summary><c>HRESULT f(Point3D origin, Vector3D axisX, Vector3D axisZ, IDispatch** result)</c>.</summary>
    PointTwoVectorsToInterface,

    /// <summary><c>HRESULT f(Vector3D value)</c>.</summary>
    Vector3DIn,

    /// <summary><c>HRESULT f(GUID* result)</c>.</summary>
    GuidOut,

    /// <summary><c>HRESULT f(Placement3D value)</c>.</summary>
    Placement3DIn,

    /// <summary><c>HRESULT f(Placement3D* result)</c>.</summary>
    Placement3DOut,

    /// <summary><c>HRESULT f(Point3D a, Point3D b, IDispatch** result)</c>.</summary>
    TwoPoint3DToInterface,

    /// <summary><c>HRESULT f(Point2D a, Point2D b, Point2D c, IDispatch** result)</c>.</summary>
    ThreePoint2DToInterface,

    /// <summary><c>HRESULT f(SAFEARRAY(ICurve2D*) curves, IDispatch** result)</c>; argument: IComObject[] of ICurve2D.</summary>
    Curve2DArrayToInterface,

    /// <summary><c>HRESULT f(GUID id, IDispatch** result)</c>.</summary>
    GuidToInterface,
}

/// <summary>
/// The only Renga members the bridge calls through the interface vtable instead of IDispatch: they take or
/// return COM records (Point2D, Point3D, Vector3D, Cube) or plain <c>[out]</c> scalars, which IDispatch late
/// binding from .NET cannot carry. The vtable slot of each member comes from the type library
/// (<see cref="ComMember.VtableSlot"/>) and is checked against the live ITypeInfo before the first call.
/// The same approach (early binding with records) is used by the open-source renga_ai project (comtypes),
/// which creates walls with IMath.CreateLineSegment2D(Point2D, Point2D) + IBaseline2DObject.SetBaseline.
/// </summary>
public static class RecordCalls
{
    public static readonly IReadOnlyDictionary<ComMember, RecordShape> Whitelist = new Dictionary<ComMember, RecordShape>
    {
        [RengaApi.ICurve2D.GetBeginPoint] = RecordShape.Point2DOut,
        [RengaApi.ICurve2D.GetEndPoint] = RecordShape.Point2DOut,
        [RengaApi.ICurve3D.GetBeginPoint] = RecordShape.Point3DOut,
        [RengaApi.ICurve3D.GetEndPoint] = RecordShape.Point3DOut,
        [RengaApi.IPlacement3D.Origin] = RecordShape.Point3DOut,
        [RengaApi.IPlacement3D.AxisX] = RecordShape.Vector3DOut,
        [RengaApi.IPlacement3D.AxisZ] = RecordShape.Vector3DOut,
        [RengaApi.IPlacement3D.Move] = RecordShape.Vector3DIn,
        [RengaApi.IModel.GetBoundingBox] = RecordShape.CubeOut,
        [RengaApi.IGrid.GetVertexComponents] = RecordShape.IndexToThreeFloats,
        [RengaApi.IMath.CreateLineSegment2D] = RecordShape.TwoPoint2DToInterface,
        [RengaApi.IMath.CreatePlacement3D] = RecordShape.PointTwoVectorsToInterface,
        [RengaApi.IMath.CreateLineSegment3D] = RecordShape.TwoPoint3DToInterface,
        [RengaApi.IMath.CreateArc2DByThreePoints] = RecordShape.ThreePoint2DToInterface,

        // Closed contours (floors, roofs, rooms...) and polylines: SDK sample Baseline2DObjectEditing builds a
        // rectangle with CreateCompositeCurve2D(segments) and sets it with IBaseline2DObject.SetBaseline.
        [RengaApi.IMath.CreateCompositeCurve2D] = RecordShape.Curve2DArrayToInterface,

        // Undo history, as in the SDK 2.50 samples ObjectCreation and Baseline2DObjectEditing:
        // Project.CreateOperationWithUndo(model.Id). Plain IProject.CreateOperation records no undo step.
        [RengaApi.IModel.Id] = RecordShape.GuidOut,

        // Position of objects at creation, as in the SDK sample ObjectCreation (args.Placement3D). For dependent
        // objects (doors, windows) this is the only way: Renga 9.3 ignores ILevelObject.SetPlacement for them.
        [RengaApi.INewEntityArgs.Put_Placement3D] = RecordShape.Placement3DIn,
        [RengaApi.IPort.GlobalPlacement] = RecordShape.Placement3DOut,
        [RengaApi.IProject.CreateOperationWithUndo] = RecordShape.GuidToInterface,
        [RengaApi.IProject.GetUndoStack] = RecordShape.GuidToInterface,
    };

    /// <summary>Validation shared by the real and fake implementations of <see cref="IComObject.InvokeRecord"/>.</summary>
    public static RecordShape Validate(IComObject target, ComMember member, object?[] args)
    {
        if (!string.Equals(member.Interface, target.InterfaceName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Programming error: member {member} invoked on an object wrapped as {target.InterfaceName}.");
        }

        if (!Whitelist.TryGetValue(member, out var shape))
        {
            throw new BridgeException(ErrorCodes.NotSupported, $"API member {member} is not an allowed record call.", new { member = member.Signature });
        }

        if (member.VtableSlot < 7)
        {
            throw new InvalidOperationException($"Programming error: no vtable slot for {member}.");
        }

        var ok = shape switch
        {
            RecordShape.Point2DOut or RecordShape.Point3DOut or RecordShape.Vector3DOut or RecordShape.CubeOut or RecordShape.GuidOut or RecordShape.Placement3DOut => args.Length == 0,
            RecordShape.GuidToInterface => args is [Guid],
            RecordShape.Placement3DIn => args is [Placement3D],
            RecordShape.TwoPoint3DToInterface => args is [Point3D, Point3D],
            RecordShape.ThreePoint2DToInterface => args is [Point2D, Point2D, Point2D],
            RecordShape.Curve2DArrayToInterface => args is [IComObject[] { Length: > 0 } curves] && curves.All(c => c.InterfaceName == RengaApi.ICurve2D.InterfaceName),
            RecordShape.IndexToThreeFloats => args is [int],
            RecordShape.TwoPoint2DToInterface => args is [Point2D, Point2D],
            RecordShape.PointTwoVectorsToInterface => args is [Point3D, Vector3D, Vector3D],
            RecordShape.Vector3DIn => args is [Vector3D],
            _ => false,
        };
        if (!ok)
        {
            throw new InvalidOperationException($"Programming error: wrong arguments for record call {member} ({shape}).");
        }

        return shape;
    }
}
