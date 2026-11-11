using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using ZiYueBot.Core;

namespace ZiYueBot.QQ.Public;

public static partial class Parser
{
    public static string BotOpenId { get; set; } = string.Empty;

    public static async Task InitializeUserNames(JsonNode? mentions)
    {
    }

    // 由于官方框架过于弱智，这里不解析图片，所以只有文字
    public static MessageChain ParseMessage(JsonNode data, out string? forwardMessage)
    {
        MessageChain chain = [];
        forwardMessage = data["parallel_message"]?["msg_nodes"]?[0]?["content"]?.GetValue<string?>();
        string raw = data["content"]?.GetValue<string>() ?? string.Empty;

        int textStart = 0;
        foreach (Match match in MentionRegex().Matches(raw))
        {
            if (match.Index > textStart)
                chain.Add(new TextMessageEntity(raw[textStart..match.Index]));

            long userId = OpenIdMappings.MappingOpenId(match.Groups[1].Value, OpenIdType.User).GetAwaiter().GetResult();
            chain.Add(new PingMessageEntity(userId));
            textStart = match.Index + match.Length;
        }

        if (textStart < raw.Length - 1)
            chain.Add(new TextMessageEntity(raw[textStart..]));

        return chain;
    }

    [GeneratedRegex("<@([^>]+)>")]
    private static partial Regex MentionRegex();
}