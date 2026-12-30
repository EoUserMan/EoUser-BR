using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Empostor.Api.Events;
using Empostor.Api.Events.Player;
using Empostor.Api.Games;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

public sealed class RoomCodeListener : IEventListener
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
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
        var gameCode = e.Game.Code.ToString().ToUpperInvariant();
        var players = e.Game.Players
            .Select(player =>
            {
                var friendCode = player.Client.FriendCode?.Trim() ?? "";
                var info = player.Character.PlayerInfo;
                var name = string.IsNullOrWhiteSpace(info.PlayerName)
                    ? friendCode.Split('#')[0]
                    : info.PlayerName;
                return new MatchParticipant(
                    friendCode,
                    name,
                    info.IsImpostor ? "Impostor" : "Tripulante",
                    player.Character.PlayerId);
            })
            .Where(player => !string.IsNullOrWhiteSpace(player.FriendCode) && player.FriendCode.Contains('#'))
            .GroupBy(player => player.FriendCode, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

        _startedMatches[gameCode] = new StartedMatch(
            Guid.NewGuid().ToString("N"),
            gameCode,
            DateTimeOffset.UtcNow,
            players);

        _logger.LogInformation(
            "[EoUser-BR] Tracking match {GameCode} for {PlayerCount} registered players.",
            gameCode, players.Length);
    }

    [EventListener]
    public void OnPlayerMurder(IPlayerMurderEvent e)
    {
        try
        {
            if (e.Result.ToString().StartsWith("Failed", StringComparison.OrdinalIgnoreCase))
                return;

            var gameCode = e.ClientPlayer.Game.Code.ToString().ToUpperInvariant();
            if (!_startedMatches.TryGetValue(gameCode, out var match))
                return;

            var killerFriendCode = e.ClientPlayer.Client.FriendCode?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(killerFriendCode) || !killerFriendCode.Contains('#'))
                return;

            var killerName = e.PlayerControl.PlayerInfo.PlayerName;
            var victimInfo = e.Victim.PlayerInfo;
            var victimPlayer = match.Players.FirstOrDefault(player => player.PlayerId == e.Victim.PlayerId);
            var victimName = !string.IsNullOrWhiteSpace(victimInfo.PlayerName)
                ? victimInfo.PlayerName
                : victimPlayer?.DisplayName ?? "Jogador";
            var victimFriendCode = victimPlayer?.FriendCode ?? "";

            match.Kills.Enqueue(new MatchHistoryKill(
                killerFriendCode,
                string.IsNullOrWhiteSpace(killerName) ? killerFriendCode.Split('#')[0] : killerName,
                victimFriendCode,
                victimName,
                DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[EoUser-BR] Could not record a kill event.");
        }
    }

    [EventListener]
    public async ValueTask OnGameEnded(IGameEndedEvent e)
    {
        var gameCode = e.Game.Code.ToString().ToUpperInvariant();
        if (!_startedMatches.TryRemove(gameCode, out var match))
            return;

        var finalAlive = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var player in e.Game.Players)
            {
                var friendCode = player.Client.FriendCode?.Trim();
                if (string.IsNullOrWhiteSpace(friendCode) || !friendCode.Contains('#'))
                    continue;

                finalAlive[friendCode] = !player.Character.PlayerInfo.IsDead;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[EoUser-BR] Final player states were not available for {GameCode}.", gameCode);
        }

        var endedAt = DateTimeOffset.UtcNow;
        foreach (var friendCode in match.FriendCodes)
        {
            try
            {
                await SendMatchCompleteAsync(friendCode, match.MatchId, gameCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "[EoUser-BR] Could not save completed match for {FriendCode}.",
                    friendCode);
            }
        }

        try
        {
            var history = new MatchHistoryPayload(
                match.MatchId,
                gameCode,
                match.StartedAt,
                endedAt,
                Math.Max(0, (int)(endedAt - match.StartedAt).TotalSeconds),
                20,
                match.Players.Select(player => new MatchHistoryPlayer(
                    player.FriendCode,
                    player.DisplayName,
                    player.Role,
                    finalAlive.TryGetValue(player.FriendCode, out var alive) ? alive : null)).ToArray(),
                match.Kills.ToArray());

            await SendMatchHistoryAsync(history);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[EoUser-BR] Could not save detailed match history for {GameCode}.", gameCode);
        }
    }

    private async Task SendCodeCollectionAsync(string friendCode, string code)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"code\n{friendCode.Trim().ToLowerInvariant()}\n{code}\n{timestamp}";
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
        var canonical = $"match\n{friendCode.Trim().ToLowerInvariant()}\n{matchId}\n{gameCode}\n{timestamp}";
        var signature = Sign(canonical);
        using var response = await Http.PostAsJsonAsync(
            "http://127.0.0.1:22024/internal/matches/complete",
            new MatchCompleteRequest(friendCode, matchId, gameCode, timestamp, signature));
        if (!response.IsSuccessStatusCode)
            _logger.LogWarning("[EoUser-BR] Match stats API returned HTTP {StatusCode}.", (int)response.StatusCode);
    }

    private async Task SendMatchHistoryAsync(MatchHistoryPayload match)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var payload = JsonSerializer.Serialize(match, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        var canonical = $"match-history\n{payloadHash}\n{timestamp}";
        var signature = Sign(canonical);
        using var response = await Http.PostAsJsonAsync(
            "http://127.0.0.1:22024/internal/matches/history",
            new MatchHistoryRequest(match, timestamp, signature));
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            _logger.LogWarning(
                "[EoUser-BR] Detailed match history API returned HTTP {StatusCode}: {Body}",
                (int)response.StatusCode, body);
        }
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

    private sealed class StartedMatch
    {
        public StartedMatch(string matchId, string gameCode, DateTimeOffset startedAt, MatchParticipant[] players)
        {
            MatchId = matchId;
            GameCode = gameCode;
            StartedAt = startedAt;
            Players = players;
        }

        public string MatchId { get; }
        public string GameCode { get; }
        public DateTimeOffset StartedAt { get; }
        public MatchParticipant[] Players { get; }
        public string[] FriendCodes => Players.Select(player => player.FriendCode).ToArray();
        public ConcurrentQueue<MatchHistoryKill> Kills { get; } = new();
    }

    private sealed record MatchParticipant(string FriendCode, string DisplayName, string Role, int PlayerId);
    private sealed record MatchHistoryPlayer(string FriendCode, string DisplayName, string Role, bool? IsAliveAtEnd);
    private sealed record MatchHistoryKill(string KillerFriendCode, string KillerName, string VictimFriendCode, string VictimName, DateTimeOffset At);
    private sealed record MatchHistoryPayload(
        string MatchId,
        string GameCode,
        DateTimeOffset StartedAt,
        DateTimeOffset EndedAt,
        int DurationSeconds,
        int XpEarned,
        IReadOnlyList<MatchHistoryPlayer> Players,
        IReadOnlyList<MatchHistoryKill> Kills);
    private sealed record MatchHistoryRequest(MatchHistoryPayload Match, long Timestamp, string Signature);
    private sealed record CodeCollectionRequest(string FriendCode, string Code, long Timestamp, string Signature);
    private sealed record MatchCompleteRequest(string FriendCode, string MatchId, string GameCode, long Timestamp, string Signature);

    private sealed class RoomCodeEntry
    {
        public RoomCodeEntry() { }
        public string FriendCode { get; set; } = "";
        public string RoomCode { get; set; } = "";
    }
}
