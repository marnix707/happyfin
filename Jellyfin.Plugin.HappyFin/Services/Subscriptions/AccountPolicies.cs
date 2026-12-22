using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Users;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>Reading and writing account rights; replaceable in tests.</summary>
public interface IAccountPolicies
{
    /// <summary>All accounts.</summary>
    IReadOnlyList<SubscriberAccount> All();

    /// <summary>One account, or null when it no longer exists.</summary>
    SubscriberAccount? Get(Guid userId);

    /// <summary>Writes the rights.</summary>
    Task SetAccessAsync(Guid userId, AccountAccess access);

    /// <summary>Writes the streaming limit (bits per second, 0 = none).</summary>
    Task SetBitrateAsync(Guid userId, int bitsPerSecond);
}

/// <summary>
/// The Jellyfin side: the same user policy the dashboard edits (Users -> a user -> Profile/Access), read with
/// <c>GetUserDto</c> and written with <c>UpdatePolicyAsync</c>, so all other rights stay as they are.
/// LET OP: aanpassen aan 12.4.
/// </summary>
public sealed class JellyfinAccountPolicies : IAccountPolicies
{
    private readonly IUserManager _userManager;

    /// <summary>Created by dependency injection.</summary>
    public JellyfinAccountPolicies(IUserManager userManager) => _userManager = userManager;

    /// <inheritdoc />
    public IReadOnlyList<SubscriberAccount> All() =>
        _userManager.GetUsersIds().Select(Get).Where(a => a is not null).Select(a => a!).ToList();

    /// <inheritdoc />
    public SubscriberAccount? Get(Guid userId)
    {
        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            return null;
        }

        var p = Policy(user);
        return new SubscriberAccount(
            userId,
            user.Username,
            user.Permissions.Any(x => x.Kind == PermissionKind.IsAdministrator && x.Value),
            new AccountAccess(
                p.IsDisabled,
                p.EnableMediaPlayback,
                p.EnableContentDownloading,
                p.EnableAllFolders,
                p.EnabledFolders ?? [],
                p.EnableAllChannels,
                p.EnabledChannels ?? [],
                p.EnableLiveTvAccess),
            p.RemoteClientBitrateLimit);
    }

    /// <inheritdoc />
    public Task SetAccessAsync(Guid userId, AccountAccess access) => UpdateAsync(userId, p =>
    {
        p.IsDisabled = access.IsDisabled;
        p.EnableMediaPlayback = access.Playback;
        p.EnableContentDownloading = access.Downloading;
        p.EnableAllFolders = access.AllFolders;
        p.EnabledFolders = access.Folders;
        p.EnableAllChannels = access.AllChannels;
        p.EnabledChannels = access.Channels;
        p.EnableLiveTvAccess = access.LiveTv;
    });

    /// <inheritdoc />
    public Task SetBitrateAsync(Guid userId, int bitsPerSecond) => UpdateAsync(userId, p => p.RemoteClientBitrateLimit = bitsPerSecond);

    private UserPolicy Policy(User user) => _userManager.GetUserDto(user, null).Policy;

    private Task UpdateAsync(Guid userId, Action<UserPolicy> change)
    {
        var user = _userManager.GetUserById(userId) ?? throw new InvalidOperationException("Account not found.");
        var policy = Policy(user);
        change(policy);
        return _userManager.UpdatePolicyAsync(userId, policy);
    }
}
