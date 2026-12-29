using System.Net.Http.Json;
using Empostor.Api.Events;
using Empostor.Api.Events.Game.Player;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

/// <summary>
/// Applies the EoUser-BR verified mark to approved players.
/// The server sends the updated name to every connected client.
/// </summary>
public sealed class VerifiedBadgeListener : IEventListener
{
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

            if (profile?.Verified != true)
                return;

            var originalName = playerInfo.CurrentOutfit.PlayerName;
            if (string.IsNullOrWhiteSpace(originalName))
                originalName = playerInfo.PlayerName;

            if (string.IsNullOrWhiteSpace(originalName) || originalName.Contains("✓\u20DD", StringComparison.Ordinal))
                return;

            // White player -> black mark. Black and every other color -> white mark.
            var colorName = playerInfo.CurrentOutfit.Color.ToString();
            var badgeColor = string.Equals(colorName, "White", StringComparison.OrdinalIgnoreCase)
                ? "#111111"
                : "#FFFFFF";

            // U+20DD encloses the check mark in a circle. TMP color tags are rendered by Among Us.
            var decoratedName = $"<color={badgeColor}>✓\u20DD</color> {originalName}";
            await e.PlayerControl.SetNameAsync(decoratedName);

            _logger.LogInformation(
                "[EoUser-BR] Verified badge applied to {FriendCode}.",
                friendCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[EoUser-BR] Could not apply verified badge to {FriendCode}.",
                friendCode);
        }
    }

    private sealed class ProfileStatus
    {
        public bool Verified { get; set; }
    }
}
