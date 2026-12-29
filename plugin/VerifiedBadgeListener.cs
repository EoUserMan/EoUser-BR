using System.Net.Http.Json;
using Empostor.Api.Events;
using Empostor.Api.Events.Game.Player;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

/// <summary>
/// Looks up the player's verified status and adds an invisible client-mod marker
/// to the replicated player name. The client replaces that marker with a Unity Sprite.
/// </summary>
public sealed class VerifiedBadgeListener : IEventListener
{
    // Marker contract shared with client/EoUserBRBadge/BadgeOverlay.cs.
    // U+2063 = normal white check; U+2064 = dark check for a White player.
    private const string WhiteCheckMarker = "\u2063";
    private const string DarkCheckMarker = "\u2064";
    private const string OldUnicodeBadge = "✓\u20DD";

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

            // Remove a marker left by an older session before deciding what to apply.
            var cleanName = currentName
                .Replace(WhiteCheckMarker, string.Empty, StringComparison.Ordinal)
                .Replace(DarkCheckMarker, string.Empty, StringComparison.Ordinal)
                .Replace(OldUnicodeBadge, string.Empty, StringComparison.Ordinal)
                .TrimStart();

            if (string.IsNullOrWhiteSpace(cleanName))
                return;

            if (profile?.Verified != true)
            {
                if (!string.Equals(currentName, cleanName, StringComparison.Ordinal))
                    await e.PlayerControl.SetNameAsync(cleanName);
                return;
            }

            // White player -> dark check. Black and every other color -> white check.
            var colorName = playerInfo.CurrentOutfit.Color.ToString();
            var marker = string.Equals(colorName, "White", StringComparison.OrdinalIgnoreCase)
                ? DarkCheckMarker
                : WhiteCheckMarker;

            // The marker is invisible. EoUserBRBadge removes it locally and draws the actual Sprite.
            await e.PlayerControl.SetNameAsync(marker + cleanName);

            _logger.LogInformation(
                "[EoUser-BR] Verified badge marker applied for {FriendCode}; darkCheck={DarkCheck}.",
                friendCode,
                marker == DarkCheckMarker);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[EoUser-BR] Could not apply verified badge marker for {FriendCode}.",
                friendCode);
        }
    }

    private sealed class ProfileStatus
    {
        public bool Verified { get; set; }
    }
}
