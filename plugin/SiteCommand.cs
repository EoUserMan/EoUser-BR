using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Empostor.Api.Commands;
using Empostor.Api.Innersloth;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

public sealed class SiteCommand : ICommand
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly ILogger<SiteCommand> _logger;

    public SiteCommand(ILogger<SiteCommand> logger) => _logger = logger;

    public string Name => "site";
    public string Description => "Abre o portal privado EoUser-BR.";
    public string Usage => "site";

    public async ValueTask<bool> ExecuteAsync(CommandContext ctx)
    {
        var friendCode = ctx.Sender.Client.FriendCode?.Trim();
        if (string.IsNullOrWhiteSpace(friendCode) || !friendCode.Contains('#'))
        {
            await ctx.PlayerControl.SendChatToPlayerAsync("EoUser-BR: não foi possível identificar seu Friend Code nesta conexão.", ctx.PlayerControl);
            return true;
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
            {
                var apiError = await response.Content.ReadAsStringAsync();
                throw new InvalidOperationException(
                    $"Ticket API returned HTTP {(int)response.StatusCode}: {apiError}");
            }

            var link = $"{SiteIdentity.Website}?t={token}";
            await ctx.Sender.Client.DisconnectAsync(
                DisconnectReason.Custom,
                $"Você foi desconectado para acessar o portal EoUser-BR com segurança.\nO link privado de acesso está abaixo:\n\n<color=#55AAFF><link=\"{link}\">{link}</link></color>");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[EoUser-BR] Could not create private site ticket for {FriendCode}", friendCode);
            await ctx.PlayerControl.SendChatToPlayerAsync(
                "EoUser-BR: não foi possível gerar seu link privado agora. Tente novamente em instantes.",
                ctx.PlayerControl);
        }

        return true;
    }

    private sealed record TicketRequest(string Token, string FriendCode, long ExpiresAt, string Signature);
}
