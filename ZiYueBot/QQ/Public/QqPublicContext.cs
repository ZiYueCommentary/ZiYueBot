using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using ZiYueBot.Core;

namespace ZiYueBot.QQ.Public;

public class QqPublicContext(
    EventType eventType,
    string userOpenId,
    long userId,
    string userName,
    string sourceOpenId,
    string messageId,
    JsonNode? mentions) : Context
{
    public override Platform Platform => Platform.QqPublic;
    public override EventType EventType { get; } = eventType;
    public override string UserName { get; } = userName;
    public override long UserId { get; } = userId;
    public string UserOpenId { get; } = userOpenId;
    public string SourceOpenId { get; } = sourceOpenId;
    public override bool HasChannelAdmin { get; internal set; }
    public string MessageId { get; } = messageId;
    public readonly ReadOnlyDictionary<long, string> MentionedUserNames = InitializeMentionedUserNames(mentions);

    private static ReadOnlyDictionary<long, string> InitializeMentionedUserNames(JsonNode? mentions)
    {
        Dictionary<long, string> userNames = [];
        if (mentions is null) return new ReadOnlyDictionary<long, string>(userNames);
        foreach (JsonNode? node in mentions.AsArray())
        {
            long userId = OpenIdMappings.MappingOpenId(node!["member_openid"]!.GetValue<string>(), OpenIdType.User)
                .Result;
            userNames.TryAdd(userId, node["username"]!.GetValue<string>());
            if (Parser.BotOpenId == string.Empty && node["is_you"]!.GetValue<bool>())
                Parser.BotOpenId = node["id"]!.GetValue<string>();
        }

        return new ReadOnlyDictionary<long, string>(userNames);
    }

    public JsonObject ButtonToJson(ButtonMessageEntity button)
    {
        return new JsonObject
        {
            ["id"] = button.Id,
            ["render_data"] = new JsonObject
            {
                ["label"] = button.Name,
                ["style"] = 1
            },
            ["action"] = new JsonObject
            {
                ["type"] = 2,
                ["permission"] = new JsonObject
                {
                    ["type"] = 2
                },
                ["data"] = $"{button.Emoji} {button.Command}",
                ["enter"] = true
            }
        };
    }

    public override async Task SendMessage(MessageChain messageChain)
    {
        var url = $"/v2/{(EventType == EventType.DirectMessage ? "users" : "groups")}/{SourceOpenId}/messages";
        MessageChain chain =
        [
            .. messageChain.Select(source =>
                    source is ImageMessageEntity ? new TextMessageEntity("[图片]") : source)
                .ToList()
        ];
        bool markdown = false;
        JsonObject keyboard = new();
        if (messageChain.Last() is ButtonMessageEntity button)
        {
            markdown = true;
            keyboard = new JsonObject
            {
                ["content"] = new JsonObject
                {
                    ["rows"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["buttons"] = new JsonArray
                            {
                                ButtonToJson(button)
                            }
                        }
                    }
                }
            };
        }

        await ApiManager.SendApiRequest(url, markdown
            ? new JsonObject
            {
                ["msg_type"] = 2,
                ["msg_id"] = MessageId,
                ["markdown"] = new JsonObject
                {
                    ["content"] = chain.ToString(this)
                },
                ["keyboard"] = keyboard
            }
            : new JsonObject
            {
                ["msg_type"] = 0,
                ["msg_id"] = MessageId,
                ["content"] = chain.ToString(this)
            });
    }

    public override Task<string> FetchUserName(long userId)
    {
        return Task.FromResult(MentionedUserNames.GetValueOrDefault(userId, "[未知用户]"));
    }
}