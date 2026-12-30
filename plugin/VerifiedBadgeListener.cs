using System;
using System.Linq;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Empostor.Api.Events;
using Empostor.Api.Events.Game.Player;
using Empostor.Api.Innersloth;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

/// <summary>
/// Enforces versioned EoUser-BR terms acceptance and adds profile tags/badges.
/// The server-side profile API is authoritative; missing status or API errors deny entry.
/// </summary>
public sealed class VerifiedBadgeListener : IEventListener
{
    // Invisible delimiters mark the decorated prefix so reconnects can remove
    // an old tag even if that tag has since been edited or deleted.
    private const string TagStartMarker = "\u2060";
    private const string TagEndMarker = "\u2061";
    private const string VerifiedStartMarker = "\u2062";
    private const string VerifiedEndMarker = "\u2065";
    private const string LegacyTextBadge = " ✓\u20DD";
    private const string LegacyVerifiedLabel = " [Verificado]";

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

        if (string.IsNullOrWhiteSpace(friendCode) || !friendCode.Contains('#'))
        {
            await e.ClientPlayer.Client.DisconnectAsync(
                DisconnectReason.Custom,
                "EoUser-BR: não foi possível validar seu Friend Code. Atualize o jogo e tente entrar novamente.");
            return;
        }

        try
        {
            var profile = await Http.GetFromJsonAsync<ProfileStatus>(
                ProfileApi + Uri.EscapeDataString(friendCode));
            if (profile?.TermsAccepted != true)
            {
                var link = await CreateTermsTicketAsync(friendCode);
                await e.ClientPlayer.Client.DisconnectAsync(
                    DisconnectReason.Custom,
                    $"Antes de entrar nas partidas EoUser-BR, você precisa ler e aceitar os Termos de Uso no portal.\nAbra o link abaixo, marque a aceitação e depois tente entrar novamente.\n\n<color=#55AAFF><link=\"{link}\">{link}</link></color>");
                _logger.LogInformation("[EoUser-BR] {FriendCode} disconnected: terms acceptance is required.", friendCode);
                return;
            }

            if (playerInfo is null)
                return;

            var currentName = playerInfo.CurrentOutfit.PlayerName;
            if (string.IsNullOrWhiteSpace(currentName))
                currentName = playerInfo.PlayerName;

            if (string.IsNullOrWhiteSpace(currentName))
                return;

            var cleanName = RemovePreviousDecorations(currentName);
            if (string.IsNullOrWhiteSpace(cleanName))
                return;

            var tagPrefix = BuildTagPrefix(profile);
            // Color the in-game verified glyph from the authoritative profile setting.
            // Markers let reconnects remove the previous version even after its color changes.
            var verifiedSuffix = profile?.Verified == true
                ? VerifiedStartMarker + $" <color={VerifiedColorHex(profile.VerifiedColor)}>✓\u20DD</color>" + VerifiedEndMarker
                : string.Empty;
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
                "[EoUser-BR] Could not verify terms/profile for {FriendCode}; denying entry to avoid bypass.",
                friendCode);
            try
            {
                await e.ClientPlayer.Client.DisconnectAsync(
                    DisconnectReason.Custom,
                    "EoUser-BR: não foi possível confirmar sua aceitação dos termos. Verifique sua conexão e tente entrar novamente.");
            }
            catch (Exception disconnectError)
            {
                _logger.LogError(disconnectError,
                    "[EoUser-BR] Could not disconnect {FriendCode} after verification failure.",
                    friendCode);
            }
        }
    }

    private static async Task<string> CreateTermsTicketAsync(string friendCode)
    {
        const string keyPath = "/etc/eouser-br/ticket.key";
        if (!System.IO.File.Exists(keyPath))
            throw new System.IO.FileNotFoundException("EoUser-BR ticket key is missing.", keyPath);

        var secret = (await System.IO.File.ReadAllTextAsync(keyPath)).Trim();
        if (secret.Length < 32)
            throw new InvalidOperationException("EoUser-BR ticket key is invalid.");

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var signedText = $"{token}\n{friendCode.ToLowerInvariant()}\n{expiresAt}";
        var signature = Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signedText))).ToLowerInvariant();

        using var response = await Http.PostAsJsonAsync(
            "http://127.0.0.1:22024/internal/tickets",
            new TicketRequest(token, friendCode, expiresAt, signature));
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Ticket API returned HTTP {(int)response.StatusCode}.");

        return $"{SiteIdentity.Website}?t={token}";
    }

    private sealed record TicketRequest(string Token, string FriendCode, long ExpiresAt, string Signature);

    private static string BuildTagPrefix(ProfileStatus? profile)
    {
        var labels = new List<string>();
        if (profile?.RankPosition is >= 1 and <= 3)
        {
            var rankColor = profile.RankPosition switch
            {
                1 => "#FFE59A",
                2 => "#D1D5DB",
                _ => "#FFC29B"
            };
            labels.Add($"<color={rankColor}>[T {profile.RankPosition}]</color>");
        }

        var customLabels = (profile?.Tags ?? [])
            .Select(tag => new
            {
                Name = SanitizeTagName(tag.Name),
                Color = TagColorHex(tag.Color),
                Color2 = string.IsNullOrWhiteSpace(tag.Color2) ? null : TagColorHex(tag.Color2)
            })
            .Where(tag => !string.IsNullOrWhiteSpace(tag.Name))
            .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .Take(Math.Max(0, 2 - labels.Count))
            .Select(tag => RenderTag(tag.Name, tag.Color, tag.Color2));

        labels.AddRange(customLabels);
        if (labels.Count == 0)
            return string.Empty;

        return TagStartMarker + string.Join(" ", labels) + TagEndMarker + " ";
    }

    private static string RenderTag(string name, string color, string? color2)
    {
        var text = $"[{name}]";
        if (string.IsNullOrWhiteSpace(color2))
            return $"<color={color}>{text}</color>";

        var result = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            float t = text.Length <= 1 ? 0f : (float)i / (text.Length - 1);
            result.Append("<color=")
                .Append(InterpolateHex(color, color2, t))
                .Append(">")
                .Append(text[i])
                .Append("</color>");
        }
        return result.ToString();
    }

    private static string InterpolateHex(string first, string second, float amount)
    {
        int r1 = Convert.ToInt32(first.Substring(1, 2), 16);
        int g1 = Convert.ToInt32(first.Substring(3, 2), 16);
        int b1 = Convert.ToInt32(first.Substring(5, 2), 16);
        int r2 = Convert.ToInt32(second.Substring(1, 2), 16);
        int g2 = Convert.ToInt32(second.Substring(3, 2), 16);
        int b2 = Convert.ToInt32(second.Substring(5, 2), 16);
        int r = (int)Math.Round(r1 + (r2 - r1) * amount);
        int g = (int)Math.Round(g1 + (g2 - g1) * amount);
        int b = (int)Math.Round(b1 + (b2 - b1) * amount);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static string TagColorHex(string? color) => color?.Trim().ToLowerInvariant() switch
    {
        "white" => "#F1F4F7",
        "red" => "#FF9CA3",
        "blue" => "#9CC9FF",
        "purple" => "#D8B5FF",
        "yellow" => "#FFE19B",
        "orange" => "#FFC29B",
        "pink" => "#FFB5D2",
        "cyan" => "#9CECF4",
        "lime" => "#D1F59A",
        "teal" => "#98E6D3",
        "indigo" => "#B9BAFF",
        "magenta" => "#F2A8EC",
        "gold" => "#FFE59A",
        "gray" => "#D1D5DB",
        "black" => "#F2F3F4",
        "coral" => "#FFB1A6",
        "sky" => "#A8DDFF",
        _ => "#9AF0C2"
    };

    private static string VerifiedColorHex(string? color) => color?.Trim().ToLowerInvariant() switch
    {
        "white" => "#F1F4F7",
        "red" => "#FF9CA3",
        "blue" => "#9CC9FF",
        "purple" => "#D8B5FF",
        "yellow" => "#FFE19B",
        "orange" => "#FFC29B",
        "pink" => "#FFB5D2",
        "cyan" => "#9CECF4",
        "lime" => "#D1F59A",
        "teal" => "#98E6D3",
        "indigo" => "#B9BAFF",
        "magenta" => "#F2A8EC",
        "gold" => "#FFE59A",
        "black" => "#F2F3F4",
        "coral" => "#FFB1A6",
        "sky" => "#A8DDFF",
        "mint" => "#9AF0C2",
        _ => "#D1D5DB"
    };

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
        var clean = RemoveMarkedSegment(value, VerifiedStartMarker, VerifiedEndMarker)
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
        if (clean.EndsWith(LegacyVerifiedLabel, StringComparison.Ordinal))
            clean = clean[..^LegacyVerifiedLabel.Length].TrimEnd();

        return clean;
    }

    private static string RemoveMarkedSegment(string value, string startMarker, string endMarker)
    {
        var clean = value;
        while (true)
        {
            var start = clean.IndexOf(startMarker, StringComparison.Ordinal);
            if (start < 0) return clean;
            var end = clean.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                clean = clean.Remove(start, startMarker.Length);
                continue;
            }
            clean = clean.Remove(start, end + endMarker.Length - start);
        }
    }

    private sealed class ProfileStatus
    {
        public bool TermsAccepted { get; set; }
        public bool Verified { get; set; }
        public string? VerifiedColor { get; set; }
        public int? RankPosition { get; set; }
        public List<ProfileTag>? Tags { get; set; }
    }

    private sealed class ProfileTag
    {
        public string? Name { get; set; }
        public string? Color { get; set; }
        public string? Color2 { get; set; }
    }
}
