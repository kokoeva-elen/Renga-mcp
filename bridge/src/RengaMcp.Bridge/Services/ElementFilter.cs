using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Protocol;

namespace RengaMcp.Bridge.Services;

/// <summary>
/// Common element filter. Cheap checks run first (ids, type) so that expensive
/// COM calls are made only for candidates.
/// </summary>
public sealed class ElementFilter
{
    public HashSet<int>? Ids { get; init; }

    public HashSet<Guid>? Types { get; init; }

    public HashSet<int>? LevelIds { get; init; }

    public bool? HasLevel { get; init; }

    public string? NameContains { get; init; }

    public bool IsEmpty => Ids is null && Types is null && LevelIds is null && HasLevel is null && NameContains is null;

    public static ElementFilter FromParams(Params p, int maxIds)
    {
        var ids = p.GetIntArray("ids", maxIds);
        var types = p.GetStringArray("types", 100);
        var levels = p.GetIntArray("level_ids", 1000);
        var nameContains = p.GetOptionalString("name_contains", 256);
        bool? hasLevel = p.Has("has_level") ? p.GetBool("has_level", false) : null;
        return new ElementFilter
        {
            Ids = ids.Count > 0 ? ids.ToHashSet() : null,
            Types = types.Count > 0 ? types.Select(Catalog.ResolveEntityType).ToHashSet() : null,
            LevelIds = levels.Count > 0 ? levels.ToHashSet() : null,
            HasLevel = hasLevel,
            NameContains = string.IsNullOrWhiteSpace(nameContains) ? null : nameContains.Trim(),
        };
    }

    public bool MatchesId(int id) => Ids is null || Ids.Contains(id);

    public bool Matches(ElementReader e)
    {
        if (Types is not null && !Types.Contains(e.TypeGuid))
        {
            return false;
        }

        if (NameContains is not null && !e.Name.Contains(NameContains, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (HasLevel is bool hl && (e.LevelId is not null) != hl)
        {
            return false;
        }

        if (LevelIds is not null && (e.LevelId is not int l || !LevelIds.Contains(l)))
        {
            return false;
        }

        return true;
    }
}

/// <summary>Offset/limit paging with validation.</summary>
public readonly record struct Paging(int Offset, int Limit)
{
    public static Paging FromParams(Params p, int defaultLimit, int maxLimit)
    {
        var offset = p.GetInt("offset", 0, 0, int.MaxValue);
        var limit = p.GetInt("limit", defaultLimit, 1, int.MaxValue);
        if (limit > maxLimit)
        {
            throw new BridgeException(ErrorCodes.LimitExceeded, $"'limit' must not exceed {maxLimit}.", new { field = "limit", max = maxLimit });
        }

        return new Paging(offset, limit);
    }
}
