using System;
using System.Linq;
using System.Net.Http.Json;
using Empostor.Api.Events;
using Empostor.Api.Events.Game.Player;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

/// <summary>
/// Adds CC tags before the player name and the verified label after it.
/// Tags are read from the public EoUser-BR profile API.
/// </summary>
public sealed class VerifiedBadgeListener : IEventListener
{
    // Invisible delimiters mark the decorated prefix so reconnects can remove
    // an old tag even if that tag has since been edited or deleted.
    private const string TagStartMarker = "\u2060";
    private const string TagEndMarker = "\u2061";
    private const string LegacyTextBadge = " ✓\u20DD";
    private const string VerifiedLabel = " [Verificado]";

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

            var cleanName = RemovePreviousDecorations(currentName);
            if (string.IsNullOrWhiteSpace(cleanName))
                return;

            var tagPrefix = BuildTagPrefix(profile);
            var verifiedSuffix = profile?.Verified == true ? VerifiedLabel : string.Empty;
            var desiredName = tagPrefix + cleanName + verifiedSuffix;

            if (!string.Equals(currentName, desiredName, StringComparison.Ordinal))
                await e.PlayerControl.SetNameAsync(desiredName);

            if (!string.IsNullOrEmpty(tagPrefix) || profile?.Verified == true)
            {
                _logger.LogInformation(
                    "[EoUser-BR] Name decorations applied for {FriendCode}: tags={TagCount}, verified={Verified}.",
                    friendCode,
                    profile?.Tags?.Count ?? 0,
                    profile?.Verified == true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "[EoUser-BR] Could not apply profile tags for {FriendCode}.",
                friendCode);
        }
    }

    private static string BuildTagPrefix(ProfileStatus? profile)
    {
        var labels = (profile?.Tags ?? [])
            .Select(tag => SanitizeTagName(tag.Name))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(2)
            .Select(name => "[" + name + "]")
            .ToArray();

        if (labels.Length == 0)
            return string.Empty;

        return TagStartMarker + string.Join(" ", labels) + TagEndMarker + " ";
    }

    private static string SanitizeTagName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var safe = new string(value.Trim()
            .Where(character => char.IsLetterOrDigit(character) || character is ' ' or '_' or '-')
            .ToArray());

        safe = string.Join(" ", safe.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return safe.Length > 14 ? safe[..14] : safe;
    }

    private static string RemovePreviousDecorations(string value)
    {
        var clean = value
            .Replace("\u2063", string.Empty, StringComparison.Ordinal)
            .Replace("\u2064", string.Empty, StringComparison.Ordinal)
            .Replace(LegacyTextBadge, string.Empty, StringComparison.Ordinal);

        while (true)
        {
            var start = clean.IndexOf(TagStartMarker, StringComparison.Ordinal);
            if (start < 0)
                break;

            var end = clean.IndexOf(TagEndMarker, start + TagStartMarker.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                clean = clean.Remove(start, TagStartMarker.Length);
                continue;
            }

            clean = clean.Remove(start, end + TagEndMarker.Length - start);
        }

        clean = clean.Trim();
        if (clean.EndsWith(VerifiedLabel, StringComparison.Ordinal))
            clean = clean[..^VerifiedLabel.Length].TrimEnd();

        return clean;
    }

    private sealed class ProfileStatus
    {
        public bool Verified { get; set; }
        public List<ProfileTag>? Tags { get; set; }
    }

    private sealed class ProfileTag
    {
        public string? Name { get; set; }
    }
}
