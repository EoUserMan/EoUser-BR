using Empostor.Api.Commands;

namespace EoUserBRPlugin;

public sealed class SiteCommand : ICommand
{
    public string Name => "site";
    public string Description => "Mostra seu Friend Code e o endereço do site EoUser-BR.";
    public string Usage => "#site";

    public async ValueTask<bool> ExecuteAsync(CommandContext ctx)
    {
        var message = SiteIdentity.BuildReply(ctx.Sender.Client.FriendCode);
        await ctx.PlayerControl.SendChatToPlayerAsync(message, ctx.PlayerControl);
        return true;
    }
}