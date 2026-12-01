using Discord;
using Discord.WebSocket;
using ZiYueBot.Core;
using ZiYueBot.Utils;

namespace ZiYueBot.Discord;

public class DiscordContext(EventType eventType, string userName, long userId, SocketSlashCommand socket) : Context
{
    public override Platform Platform => Platform.Discord;
    public override EventType EventType { get; } = eventType;
    public override string UserName { get; } = userName;
    public override long UserId { get; } = userId;

    public override bool HasChannelAdmin
    {
        get =>
            EventType == EventType.GroupMessage && ZiYueBot.Instance.Discord.GetGuild(Socket.GuildId!.Value)
                .GetUser((ulong)UserId)
                .GuildPermissions.KickMembers;
        internal set { }
    }

    public SocketSlashCommand Socket { get; } = socket;

    /// 由于 Discord 默认回复调用消息，所以第一条需要采取回复，之后的消息必须以普通消息的形式发送。
    private bool _firstInvoke = true;

    public override async Task SendMessage(MessageChain messageChain)
    {
        IEnumerable<FileAttachment> images = messageChain.Where(message => message.Type == MessageEntityType.Image)
            .Select(message =>
            {
                ImageMessageEntity image = (ImageMessageEntity)message;
                return new FileAttachment(image.GetStreamAsync().GetAwaiter().GetResult(), image.FileName);
            });
        IEnumerable<string> text = messageChain.Where(message => message.Type != MessageEntityType.Image)
            .Select(message =>
            {
                return message switch
                {
                    TextMessageEntity text => text.Text,
                    PingMessageEntity ping =>
                        $" {Socket.Channel.GetUserAsync((ulong)ping.UserId).GetAwaiter().GetResult().Mention} ",
                    _ => message.ToString(this)
                };
            });
        ComponentBuilder? buttonBuilder = null;
        if (messageChain.Last() is ButtonMessageEntity button)
        {
            buttonBuilder = new ComponentBuilder().WithButton(button.Name, button.Command, emote: new Emoji(button.Emoji));
        }

        string textContent = string.Concat(text);

        if (_firstInvoke)
        {
            FileAttachment[] imageArray = [.. images];

            if (imageArray.Length > 0)
            {
                await Socket.DeferAsync();
                await Socket.FollowupWithFilesAsync(imageArray, textContent, components: buttonBuilder?.Build());
            }
            else
            {
                await Socket.RespondAsync(textContent, components: buttonBuilder?.Build());
            }

            _firstInvoke = false;
            return;
        }

        await Socket.Channel.SendFilesAsync(images, textContent, components: buttonBuilder?.Build());
    }

    public override async Task<string> FetchUserName(long userId)
    {
        IUser? user = await Socket.Channel.GetUserAsync((ulong)userId);
        if (user is not null) return user.GlobalName;

        DiscordHandler.Logger.Warn($"用户信息获取失败：{userId}");
        return "[未知用户]";
    }
}
