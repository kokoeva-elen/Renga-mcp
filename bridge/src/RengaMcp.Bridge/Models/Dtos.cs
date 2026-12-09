namespace RengaMcp.Bridge.Models;

// Data transfer objects returned by bridge methods. Serialized with snake_case names
// (see Protocol.Json). Units are always explicit in the field name or in a "unit" field.

/// <summary>Short description of a model object.</summary>
/// <param name="Id">Local object id (IModelObject.Id): unique within the open project instance only.</param>
/// <param name="UniqueId">Universal unique id (IModelObject.UniqueIdS).</param>
/// <param name="TypeId">Object type GUID (IModelObject.ObjectTypeS).</param>
/// <param name="TypeName">SDK name of the object type (EntityTypes), or "Unknown".</param>
/// <param name="Name">Localized object name (IModelObject.Name).</param>
/// <param name="LevelId">Id of the parent level (ILevelObject.LevelId), if the object is placed on a level.</param>
/// <param name="LevelName">Name of the parent level, when requested.</param>
public sealed record ElementBrief(
    int Id,
    string UniqueId,
    string TypeId,
    string TypeName,
    string Name,
    int? LevelId,
    string? LevelName);

/// <summary>Value of a Renga property (IProperty).</summary>
public sealed record PropertyValueDto(
    string Id,
    string Name,
    string Type,
    string ValueKind,
    bool HasValue,
    object? Value,
    string? Unit,
    string Source,
    bool? Writable,
    string? Expression,
    IReadOnlyList<string>? EnumItems,
    string? Note);

/// <summary>Value of a Renga parameter (IParameter).</summary>
public sealed record ParameterValueDto(
    string Id,
    string? SdkName,
    string Name,
    string DisplayName,
    string? Group,
    string ParameterType,
    string ValueType,
    bool HasValue,
    object? Value,
    string? Unit,
    bool UnitConfirmed,
    string? UnitNote,
    bool Writable,
    string? ReferencedEntityType,
    IReadOnlyList<string>? EnumItems,
    string Source);

/// <summary>Value of a Renga quantity (IQuantity), converted by Renga to the stated unit.</summary>
public sealed record QuantityValueDto(
    string Id,
    string QuantityGuid,
    string? Name,
    string Type,
    bool HasValue,
    object? Value,
    string? Unit,
    string Source);

public sealed record MaterialDto(int Id, string Name, double? DensityRaw, string? UniqueId);

public sealed record MaterialLayerDto(int Index, int? LayerId, double? ThicknessRaw, MaterialDto? Material, IReadOnlyList<QuantityValueDto>? Quantities);

public sealed record LayeredMaterialDto(int Id, string Name, int? BaseLayerIndex, IReadOnlyList<MaterialLayerDto> Layers);

/// <summary>One item of a batch write with its outcome.</summary>
public sealed record BatchItemResult(
    int Index,
    int? ElementId,
    string? Target,
    string Status,
    object? Before,
    object? After,
    string? ErrorCode,
    string? Message);

/// <summary>Summary of a write operation.</summary>
public sealed record WriteResult(
    bool DryRun,
    string Mode,
    string Status,
    int Requested,
    int Succeeded,
    int Failed,
    bool Atomic,
    IReadOnlyList<BatchItemResult> Items,
    IReadOnlyList<string> Notes);
