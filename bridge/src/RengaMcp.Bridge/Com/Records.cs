using System.Runtime.InteropServices;

namespace RengaMcp.Bridge.Com;

// COM records (VT_RECORD) of the Renga type library, with the exact field order and types of
// docs/reference/renga-typelib-9.3.32980.txt. They are blittable, so they can be passed by value or by
// pointer through the interface vtable (see RecordCalls); IDispatch late binding cannot carry them.

/// <summary>Renga record <c>Point2D</c> {e5967a03-fb1b-4524-bc7f-c0ede4ba366c}: double X, Y.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Point2D(double X, double Y);

/// <summary>Renga record <c>Vector2D</c> {2ac6a2af-5b07-4e44-bba1-8218901c178f}: double X, Y.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vector2D(double X, double Y);

/// <summary>Renga record <c>Point3D</c> {07bf0c1c-827e-4d93-ba92-76ccddc0eb76}: double X, Y, Z.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Point3D(double X, double Y, double Z);

/// <summary>Renga record <c>Vector3D</c> {51e6b05a-f970-42f6-98cf-a1ef577cf166}: double X, Y, Z.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vector3D(double X, double Y, double Z);

/// <summary>Renga record <c>Cube</c> {765bfee8-b4b5-4509-805a-3da099c20115}: Point3D MIN, MAX.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Cube(Point3D Min, Point3D Max);

/// <summary>Renga record <c>Placement3D</c> {9071c1dd-caaf-4339-b568-4ed5f913eb91}: Point3D Origin, Vector3D xAxis, Vector3D zAxis.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Placement3D(Point3D Origin, Vector3D XAxis, Vector3D ZAxis);
