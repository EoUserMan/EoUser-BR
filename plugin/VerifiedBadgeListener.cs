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
        public bool TermsAccepted { get; set; }
        public bool Verified { get; set; }
        public List<ProfileTag>? Tags { get; set; }
    }

    private sealed class ProfileTag
    {
        public string? Name { get; set; }
    }
}
