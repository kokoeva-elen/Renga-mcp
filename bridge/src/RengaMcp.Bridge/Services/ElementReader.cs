using RengaMcp.Bridge.Com;
using RengaMcp.Bridge.Com.Generated;
using RengaMcp.Bridge.Models;

namespace RengaMcp.Bridge.Services;

/// <summary>Lazily reads facts about one model object, calling Renga only when a fact is needed.</summary>
public sealed class ElementReader
{
    private readonly RengaSession session;
    private string? typeId;
    private string? name;
    private string? uniqueId;
    private int? levelId;
    private bool levelRead;
    private IComObject? levelObject;
    private string? mark;
    private bool markRead;

    public ElementReader(RengaSession session, int id, IComObject obj)
    {
        this.session = session;
        Id = id;
        ComObject = obj;
    }

    public int Id { get; }

    public IComObject ComObject { get; }

    public string TypeId => typeId ??= ComObject.GetGuidString(RengaApi.IModelObject.ObjectTypeS);

    public Guid TypeGuid => Guid.TryParse(TypeId, out var g) ? g : Guid.Empty;

    public string TypeName => Catalog.TypeName(TypeId);

    public string Name => name ??= ComObject.GetString(RengaApi.IModelObject.Name);

    public string UniqueId => uniqueId ??= ComObject.GetGuidString(RengaApi.IModelObject.UniqueIdS);

    /// <summary>ILevelObject of the object, or null when the object is not placed on a level.</summary>
    public IComObject? LevelObject
    {
        get
        {
            if (!levelRead)
            {
                levelRead = true;
                levelObject = ComObject.QueryInterfaceByName(RengaApi.ILevelObject.InterfaceName);
                levelId = levelObject?.GetInt(RengaApi.ILevelObject.LevelId);
            }

            return levelObject;
        }
    }

    public int? LevelId
    {
        get
        {
            _ = LevelObject;
            return levelId is > 0 ? levelId : null;
        }
    }

    /// <summary>IObjectWithMark.Mark ("марка"), or null when not supported.</summary>
    public string? Mark
    {
        get
        {
            if (!markRead)
            {
                markRead = true;
                var m = ComObject.QueryInterfaceByName(RengaApi.IObjectWithMark.InterfaceName);
                mark = m?.GetString(RengaApi.IObjectWithMark.Mark);
            }

            return mark;
        }
    }

    public string? LevelName => LevelId is int l && session.Levels.TryGetValue(l, out var info) ? info.Name : null;

    public ElementBrief Brief(bool withLevelName = true) =>
        new(Id, UniqueId, TypeId, TypeName, Name, LevelId, withLevelName ? LevelName : null);
}
