using Empostor.Api.Events;
using Empostor.Api.Events.Player;

namespace EoUserBRPlugin;

public sealed class SiteChatListener : IEventListener
{
    [EventListener]
    public async ValueTask OnPlayerChat(IPlayerChatEvent e)
    {
        var message = e.Message.Trim();
        if (!string.Equals(message, "/site", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // The slash command is private: do not broadcast it to the room.
        e.IsCancelled = true;

        var friendCode = e.ClientPlayer.Client.FriendCode;
        var reply = SiteIdentity.BuildReply(friendCode);
        await e.PlayerControl.SendChatToPlayerAsync(reply, e.PlayerControl);
    }
}