using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Empostor.Api.Events;
using Empostor.Api.Games;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

public sealed class RoomCodeListener : IEventListener
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly ConcurrentDictionary<string, StartedMatch> _startedMatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<RoomCodeListener> _logger;
    private const string DataPath = "/var/lib/eouser-br-site-api/room-codes.json";
    private const string TicketSecretPath = "/etc/eouser-br/ticket.key";

    public RoomCodeListener(ILogger<RoomCodeListener> logger) => _logger = logger;

    [EventListener]
    public void OnGameCreation(IGameCreationEvent e)
    {
        var friendCode = e.Client?.FriendCode;
        if (string.IsNullOrWhiteSpace(friendCode) || !File.Exists(DataPath))
            return;

        try
        {
            var json = File.ReadAllText(DataPath);
            var mappings = JsonSerializer.Deserialize<List<RoomCodeEntry>>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            var mapping = mappings.FirstOrDefault(x =>
                string.Equals(x.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase));
            if (mapping is null || string.IsNullOrWhiteSpace(mapping.RoomCode))
                return;

            var code = mapping.RoomCode.Trim().ToUpperInvariant();
            if ((code.Length != 4 && code.Length != 6) || code.Any(c => c < 'A' || c > 'Z'))
            {
                _logger.LogWarning("[EoUser-BR] Invalid custom room code for {FriendCode}.", friendCode);
                return;
            }

            e.GameCode = new GameCode(code);
            _logger.LogInformation("[EoUser-BR] Applied personalized room code {Code} for {FriendCode}.", code, friendCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[EoUser-BR] Could not apply personalized room code for {FriendCode}.", friendCode);
        }
    }


    [EventListener]
    public async ValueTask OnGameCreated(IGameCreatedEvent e)
    {
        var friendCode = e.Host?.FriendCode?.Trim();
        var gameCode = e.Game.Code.ToString().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(friendCode) || !friendCode.Contains('#'))
            return;

        try
        {
            if (!File.Exists(DataPath))
                return;

            var mappings = JsonSerializer.Deserialize<List<RoomCodeEntry>>(
                await File.ReadAllTextAsync(DataPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

            var wasAssigned = mappings.Any(x =>
                string.Equals(x.FriendCode, friendCode, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.RoomCode, gameCode, StringComparison.OrdinalIgnoreCase));
            if (!wasAssigned)
                return;

            await SendCodeCollectionAsync(friendCode, gameCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "[EoUser-BR] Could not register collected room code {Code} for {FriendCode}.",
                gameCode, friendCode);
        }
    }

    [EventListener]
    public void OnGameStarted(IGameStartedEvent e)
    {
        var gameCode = e.Game.Code.ToString();
        var friendCodes = e.Game.Players
            .Select(player => player.Client.FriendCode?.Trim())
            .Where(code => !string.IsNullOrWhiteSpace(code) && code.Contains('#'))
            .Select(code => code!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        _startedMatches[gameCode] = new StartedMatch(Guid.NewGuid().ToString("N"), friendCodes);
        _logger.LogInformation(
            "[EoUser-BR] Tracking match {GameCode} for {PlayerCount} players.",
            gameCode, friendCodes.Length);
    }

    [EventListener]
    public async ValueTask OnGameEnded(IGameEndedEvent e)
    {
        var gameCode = e.Game.Code.ToString();
        if (!_startedMatches.TryRemove(gameCode, out var match))
            return;

        foreach (var friendCode in match.FriendCodes)
        {
            try
            {
                await SendMatchCompleteAsync(friendCode, match.MatchId, gameCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[EoUser-BR] Could not save completed match for {FriendCode}.", friendCode);
            }
        }
    }

    private async Task SendCodeCollectionAsync(string friendCode, string code)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"code\\n{friendCode.Trim().ToLowerInvariant()}\\n{code}\\n{timestamp}";
        var signature = Sign(canonical);
        using var response = await Http.PostAsJsonAsync(
            "http://127.0.0.1:22024/internal/codes/collect",
            new CodeCollectionRequest(friendCode, code, timestamp, signature));
        if (!response.IsSuccessStatusCode)
            _logger.LogWarning("[EoUser-BR] Code collection API returned HTTP {StatusCode}.", (int)response.StatusCode);
    }

    private async Task SendMatchCompleteAsync(string friendCode, string matchId, string gameCode)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"match\\n{friendCode.Trim().ToLowerInvariant()}\\n{matchId}\\n{gameCode}\\n{timestamp}";
        var signature = Sign(canonical);
        using var response = await Http.PostAsJsonAsync(
            "http://127.0.0.1:22024/internal/matches/complete",
            new MatchCompleteRequest(friendCode, matchId, gameCode, timestamp, signature));
        if (!response.IsSuccessStatusCode)
            _logger.LogWarning("[EoUser-BR] Match stats API returned HTTP {StatusCode}.", (int)response.StatusCode);
    }

    private static string Sign(string canonical)
    {
        if (!File.Exists(TicketSecretPath))
            throw new FileNotFoundException("EoUser-BR ticket key is missing.", TicketSecretPath);

        var secret = File.ReadAllText(TicketSecretPath).Trim();
        if (secret.Length < 32)
            throw new InvalidOperationException("EoUser-BR ticket key is invalid.");

        return Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private sealed record StartedMatch(string MatchId, string[] FriendCodes);
    private sealed record CodeCollectionRequest(string FriendCode, string Code, long Timestamp, string Signature);
    private sealed record MatchCompleteRequest(string FriendCode, string MatchId, string GameCode, long Timestamp, string Signature);

    private sealed class RoomCodeEntry
    {
        public RoomCodeEntry() { }
        public string FriendCode { get; set; } = "";
        public string RoomCode { get; set; } = "";
    }
}
