using System.Text.Json;
using Empostor.Api.Events;
using Empostor.Api.Games;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

public sealed class RoomCodeListener : IEventListener
{
    private readonly ILogger<RoomCodeListener> _logger;
    private const string DataPath = "/var/lib/eouser-br-site-api/room-codes.json";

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

    private sealed class RoomCodeEntry
    {
        public RoomCodeEntry() { }
        public string FriendCode { get; set; } = "";
        public string RoomCode { get; set; } = "";
    }
}
