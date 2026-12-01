using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ZiYueBot.Utils;

namespace ZiYueBot.Core;

public class MessageChain : List<IMessageEntity>
{
    public static MessageChain operator +(string str, MessageChain chain)
    {
        return [new TextMessageEntity(str), ..chain];
    }

    public static MessageChain operator +(MessageChain chain, string str)
    {
        return [..chain, new TextMessageEntity(str)];
    }

    public bool IsEmpty() => Count == 0;
    public string Flatten() => ToString().Replace("\n", "\\n").Replace("\r", "\\r");
    public override string ToString() => ToString(null);

    public bool IsLiteralString()
    {
        return Find(entity =>
        {
            return entity switch
            {
                ImageMessageEntity => true,
                TextMessageEntity text => TextMessageEntity.DiscordEmotionRegex().IsMatch(text.Text),
                _ => false
            };
        }) is null;
    }

    public string ToString(Context? context)
    {
        IEnumerable<string> raw = this.Select(message => message.ToString(context));
        return string.Join(null, raw);
    }

    /// <summary>
    /// 将数据库里的字符串变成可被发送的消息链。所有处理的字符串都只能包含本地图片和远程图片两种数据。
    /// \u2408和\u2409包裹一个本地图片的路径，\uE000和\uE001包裹一个远程图片的路径。
    /// </summary>
    public static MessageChain FromDatabase(string message)
    {
        if (!message.Contains('\u2408') && !message.Contains('\uE000')) return [new TextMessageEntity(message)];

        MessageChain chain = [];
        int pos = 0;
        for (int i = 0; i < message.Length; i++)
        {
            switch (message[i])
            {
                case '\u2408': // 本地图片
                {
                    chain.Add(new TextMessageEntity(message.Substring(pos, i - pos - (pos == 0 ? 0 : 1))));
                    int end = message.IndexOf('\u2409', i + 1);
                    chain.Add(ImageMessageEntity.FromPath(message.Substring(i + 1, end - i - 1)));
                    i = pos = end;
                    continue;
                }
                case '\uE000': // 远程图片
                {
                    chain.Add(new TextMessageEntity(message.Substring(pos, i - pos - (pos == 0 ? 0 : 1))));
                    int end = message.IndexOf('\uE001', i + 1);
                    string path = message.Substring(i + 1, end - i - 1);
                    string filename = path[path.LastIndexOf('/')..];
                    chain.Add(new ImageMessageEntity(path, filename));
                    i = pos = end;
                    continue;
                }
            }
        }

        if (pos < message.Length - 1)
            chain.Add(new TextMessageEntity(message[(pos + (message[pos + 1] == ' ' ? 2 : 1))..]));
        return chain;
    }
}

/// <summary>
/// 消息实体类型。
/// </summary>
public enum MessageEntityType
{
    Text,
    Image,
    Ping,
    Button
}

/// <summary>
/// 消息实体。一条消息由多个消息实体组成，每个实体代表不同的文字、图片、提及。
/// </summary>
public interface IMessageEntity
{
    public MessageEntityType Type { get; }

    public string ToString(Context? context);
}

public record MarkdownMessageEntity(string Text) : TextMessageEntity(Text);

public record ButtonMessageEntity(string Emoji, string Id, string Name, string Command) : IMessageEntity
{
    public MessageEntityType Type => MessageEntityType.Button;
    public string ToString(Context? context)
    {
        return String.Empty;
    }
}

public partial record TextMessageEntity(string Text) : IMessageEntity
{
    public MessageEntityType Type => MessageEntityType.Text;

    public string ToString(Context? context)
    {
        return Text.FormatDiscordPing(context);
    }

    [GeneratedRegex("<:.*:\\d+>")]
    public static partial Regex DiscordEmotionRegex();
}

/// <summary>
/// 图片消息实体。
/// </summary>
/// <param name="Path">图片的路径，可能为本地路径、远程路径，或一个 base64 编码的二进制图片。</param>
public record ImageMessageEntity(string Path, string FileName) : IMessageEntity
{
    public MessageEntityType Type => MessageEntityType.Image;

    public string ToString(Context? context)
    {
        return "{image=" + Path + "}";
    }

    public static ImageMessageEntity FromPath(string path)
    {
        byte[] imageBytes = File.ReadAllBytes(path);
        string base64String = Convert.ToBase64String(imageBytes);
        string filename = path[path.LastIndexOf('/')..];
        return new ImageMessageEntity($"base64://{base64String}", filename);
    }
}

public record PingMessageEntity(long UserId) : IMessageEntity
{
    public MessageEntityType Type => MessageEntityType.Ping;

    public string ToString(Context? context)
    {
        if (context is null) return "{ping=" + UserId + "}";
        return $"@{context.FetchUserName(UserId).GetAwaiter().GetResult()}";
    }
}
