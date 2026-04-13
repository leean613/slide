namespace Modules.Users.Application.Users;

/// <summary>
/// Centralised cache key definitions for the Users module.
/// Use these constants in both ICachedQuery implementations and
/// command handlers that call ICacheService.RemoveAsync().
/// </summary>
public static class UserCacheKeys
{
    public static string ById(Guid userId) => $"user-by-id-{userId}";
}
