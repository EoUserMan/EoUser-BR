using Empostor.Api.Plugins;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

[EmpostorPlugin("br.eouser.eouserbr")]
public sealed class EoUserBRPlugin : PluginBase
{
    public EoUserBRPlugin(ILogger<EoUserBRPlugin> logger)
    {
        logger.LogInformation("EoUser-BR plugin loaded. Owner Friend Code: {FriendCode}", SiteIdentity.OwnerFriendCode);
    }
}

internal static class SiteIdentity
{
    public const string OwnerFriendCode = "closense#5474";
    public const string Website = "https://eouserman.github.io/EoUser-BR/";
    
    public static string BuildReply(string? friendCode)
    {
        if (string.IsNullOrWhiteSpace(friendCode))
        {
            return "EoUser-BR: não foi possível ler seu Friend Code nesta conexão.";
        }

        if (string.Equals(friendCode.Trim(), OwnerFriendCode, StringComparison.OrdinalIgnoreCase))
        {
            return $"Seu Friend Code: {friendCode}. Perfil EoUser-BR: VERIFICADO | CC | PROPRIETÁRIO. Site: {Website}";
        }

        return $"Seu Friend Code do Among Us: {friendCode}. Use esse identificador no site EoUser-BR para consultar seu perfil ou solicitar CC: {Website}";
    }
}