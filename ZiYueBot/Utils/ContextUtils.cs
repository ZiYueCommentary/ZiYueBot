using ZiYueBot.Core;
using ZiYueBot.Discord;
using ZiYueBot.QQ.Public;
using ZiYueBot.QQ.Vanilla;

namespace ZiYueBot.Utils;

public static class ContextUtils
{
    /// <summary>
    /// 获取上下文所在频道（群聊）的内部 ID。QQ 开放版的群 OpenID 会被映射为内部群 ID。
    /// </summary>
    public static async Task<long> GetChannelId(Context context)
    {
        return context switch
        {
            DiscordContext discordContext => (long)discordContext.Socket.ChannelId!,
            QqVanillaContext qqVanillaContext => qqVanillaContext.SourceUni,
            QqPublicContext qqPublicContext => await OpenIdMappings.MappingOpenId(qqPublicContext.SourceOpenId, OpenIdType.Group),
            _ => throw new ArgumentOutOfRangeException(nameof(context), context, null)
        };
    }
}
