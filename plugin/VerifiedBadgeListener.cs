using System.Net.Http.Json;
using Empostor.Api.Events;
using Empostor.Api.Events.Game.Player;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

/// <summary>
/// Adds a text-based verified mark to the replicated player name.
/// This path does not require the EoUserBRBadge client DLL.
/// </summary>
public sealed class VerifiedBadgeListener : IEventListener
{
    // U+2713 CHECK MARK + U+20DD COMBINING ENCLOSING CIRCLE.
    // The stock game's font decides whether the enclosing circle is rendered.
    private const string TextBadge = " ✓\u20DD";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(4)
    };

    private const string ProfileApi = "http://127.0.0.1:22024/profiles/";

    private readonly ILogger<VerifiedBadgeListener> _logger;

    public VerifiedBadgeListener(ILogger<VerifiedBadgeListener> logger)
    {
        _logger = logger;
    }

    [EventListener]
    public async ValueTask OnPlayerReady(IPlayerReadyEvent e)
    {
        var friendCode = e.ClientPlayer.Client.FriendCode?.Trim();
        var playerInfo = e.PlayerControl.PlayerInfo;

        if (string.IsNullOrWhiteSpace(friendCode) || playerInfo is null)
            return;

        try
        {
            var profile = await Http.GetFromJsonAsync<ProfileStatus>(
                ProfileApi + Uri.EscapeDataString(friendCode));

            var currentName = playerInfo.CurrentOutfit.PlayerName;
            if (string.IsNullOrWhiteSpace(currentName))
                currentName = playerInfo.PlayerName;

            if (string.IsNullOrWhiteSpace(currentName))
                return;

            // Remove both the previous invisible markers and this visible mark,
            // so reconnects never stack duplicate badges.
            var cleanName = currentName
                .Replace("\u2063", string.Empty, StringComparison.Ordinal)
                .Replace("\u2064", string.Empty, StringComparison.Ordinal)
                .Replace(TextBadge, string.Empty, StringComparison.Ordinal)
                .Trim();

            if (string.IsNullOrWhiteSpace(cleanName))
                return;

            var desiredName = profile?.Verified == true
                ? cleanName + TextBadge
                : cleanName;

            if (!string.Equals(currentName, desiredName, StringComparison.Ordinal))
                await e.PlayerControl.SetNameAsync(desiredName);

            if (profile?.Verified == true)
            {
                _logger.LogInformation(
                    "[EoUser-BR] Text verification mark applied for {FriendCode}.",
                    friendCode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[EoUser-BR] Could not apply verified mark for {FriendCode}.",
                friendCode);
        }
    }

    private sealed class ProfileStatus
    {
        public bool Verified { get; set; }
    }
}
