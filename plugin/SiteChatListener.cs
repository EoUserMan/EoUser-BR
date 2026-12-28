using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Empostor.Api.Events;
using Empostor.Api.Events.Player;
using Empostor.Api.Innersloth;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

public sealed class SiteChatListener : IEventListener
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly ILogger<SiteChatListener> _logger;

    public SiteChatListener(ILogger<SiteChatListener> logger)
    {
        _logger = logger;
        _logger.LogInformation("[EoUser-BR] Listener de chat /site registrado.");
    }

    [EventListener]
    public async ValueTask OnPlayerChat(IPlayerChatEvent e)
    {
        var message = e.Message.Trim();
        // O Empostor já executa #site por meio de ICommand. Este listener trata
        // os aliases com barra solicitados pela comunidade sem executar #site duas vezes.
        if (string.Equals(message, "/help", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(message, "/ajuda", StringComparison.OrdinalIgnoreCase))
        {
            e.IsCancelled = true;
            await e.PlayerControl.SendChatToPlayerAsync(
                "EoUser-BR | Comandos: /help (esta ajuda) e /site (portal privado).",
                e.PlayerControl);
            await e.PlayerControl.SendChatToPlayerAsync(
                "Empostor: #help, #ping, #players, #setcolor 0-17 e #site.",
                e.PlayerControl);
            return;
        }

        if (!string.Equals(message, "/site", StringComparison.OrdinalIgnoreCase))
            return;

        _logger.LogInformation("[EoUser-BR] Comando {Command} recebido de {FriendCode}.",
            message, e.ClientPlayer.Client.FriendCode ?? "sem-friendcode");
        e.IsCancelled = true;
        var friendCode = e.ClientPlayer.Client.FriendCode?.Trim();
        if (string.IsNullOrWhiteSpace(friendCode) || !friendCode.Contains('#'))
        {
            await e.PlayerControl.SendChatToPlayerAsync(
                "EoUser-BR: não foi possível identificar seu Friend Code nesta conexão.",
                e.PlayerControl);
            return;
        }

        try
        {
            const string keyPath = "/etc/eouser-br/ticket.key";
            if (!File.Exists(keyPath))
                throw new FileNotFoundException("Ticket key is not installed.", keyPath);

            var secret = (await File.ReadAllTextAsync(keyPath)).Trim();
            if (secret.Length < 32)
                throw new InvalidOperationException("Ticket key is invalid.");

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
                throw new InvalidOperationException($"Ticket API returned {(int)response.StatusCode}.");

            var link = $"{SiteIdentity.Website}?t={token}";
            await e.ClientPlayer.Client.DisconnectAsync(
                DisconnectReason.Custom,
                $"Para não mostrar o link no chat público, você foi desconectado. Abra: {link}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[EoUser-BR] Could not create private site ticket for {FriendCode}", friendCode);
            await e.PlayerControl.SendChatToPlayerAsync(
                "EoUser-BR: não foi possível abrir o portal agora. Tente novamente em instantes.",
                e.PlayerControl);
        }
    }

    private sealed record TicketRequest(string Token, string FriendCode, long ExpiresAt, string Signature);
}
