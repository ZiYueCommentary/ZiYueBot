using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZiYueBot.Core;

namespace ZiYueBot.QQ.Vanilla;

public class QqVanillaContext(EventType eventType, string userName, long userId, uint sourceUin) : Context
{
    public override Platform Platform => Platform.QqVanilla;
    public override EventType EventType { get; } = eventType;
    public override string UserName { get; } = userName;
    public override long UserId { get; } = userId;

    public override bool HasChannelAdmin
    {
        get
        {
            if (EventType == EventType.DirectMessage) return false;
            JsonNode response = SendApiRequest(
                new JsonObject
                {
                    ["action"] = "get_group_member_info",
                    ["params"] = new JsonObject
                    {
                        ["group_id"] = SourceUni,
                        ["user_id"] = UserId,
                        ["no_cache"] = true
                    }
                }).Result;
            string role = response["data"]!["role"]!.GetValue<string>();
            return role is "owner" or "admin";
        }
        internal set { }
    }

    /// <summary>
    /// 消息来源。根据 EventType 而变化，可能为群聊 ID，或用户 ID。
    /// </summary>
    public uint SourceUni { get; } = sourceUin;

    public override async Task SendMessage(MessageChain messageChain)
    {
        IEnumerable<JsonObject> array = messageChain
            .FindAll(message =>
                message.Type is MessageEntityType.Text or MessageEntityType.Image or MessageEntityType.Ping)
            .Select(message =>
            {
                return message.Type switch
                {
                    MessageEntityType.Text => new JsonObject
                    {
                        ["type"] = "text", ["data"] = new JsonObject { ["text"] = ((TextMessageEntity)message).Text }
                    },
                    MessageEntityType.Image => new JsonObject
                    {
                        ["type"] = "image", ["data"] = new JsonObject { ["file"] = ((ImageMessageEntity)message).Path }
                    },
                    MessageEntityType.Ping => new JsonObject
                    {
                        ["type"] = "at", ["data"] = new JsonObject { ["qq"] = ((PingMessageEntity)message).UserId }
                    },
                    _ => throw new InvalidDataException("未知消息实体类型")
                };
            });
        Thread.Sleep(Random.Shared.Next(500, 1500));
        await SendApiRequest(new JsonObject
        {
            ["action"] = EventType == EventType.DirectMessage ? "send_private_msg" : "send_group_msg",
            ["params"] = new JsonObject
            {
                [EventType == EventType.DirectMessage ? "user_id" : "group_id"] = SourceUni,
                ["message"] = new JsonArray(array.ToArray<JsonNode?>())
            }
        });
    }

    public override async Task<string> FetchUserName(long userId)
    {
        if (userId == 0) return "全体成员";
        try
        {
            JsonNode response = await SendApiRequest(
                new JsonObject
                {
                    ["action"] = "get_stranger_info",
                    ["params"] = new JsonObject
                    {
                        ["user_id"] = userId,
                        ["no_cache"] = false
                    }
                });
            return response["data"]!["nickname"]!.GetValue<string>();
        }
        catch (Exception e)
        {
            QqEvents.Logger.Warn($"用户信息获取失败：{userId}", e);
            return "[未知用户]";
        }
    }

    public static MessageChain FetchMessageContent(string messageId, out long authorUserId)
    {
        MessageChain message;
        try
        {
            JsonNode response = SendApiRequest(new JsonObject
            {
                ["action"] = "get_msg",
                ["params"] = new JsonObject
                {
                    ["message_id"] = messageId
                }
            }).GetAwaiter().GetResult();
            message = Parser.ParseMessage(response["data"]!["message"]!, out _);
            authorUserId = response["data"]!["user_id"]!.GetValue<long>();
        }
        catch (Exception e)
        {
            QqEvents.Logger.Warn("获取引用内容出错：", e);
            message = [new TextMessageEntity("[未知引用消息]")];
            authorUserId = 0;
        }

        return message;
    }

    internal static async Task<JsonNode> SendApiRequest(JsonObject json)
    {
        for (int i = 0; i < 3; i++)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);
            try
            {
                ArraySegment<byte> bytesToSend = new ArraySegment<byte>(Encoding.UTF8.GetBytes(
                    json.ToJsonString(new JsonSerializerOptions
                        { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
                await ZiYueBot.Instance.QqVanillaApi.SendAsync(bytesToSend, WebSocketMessageType.Text, true,
                    CancellationToken.None);
                StringBuilder builder = new StringBuilder();
                WebSocketReceiveResult result;
                do
                {
                    result = await ZiYueBot.Instance.QqVanillaApi.ReceiveAsync(new ArraySegment<byte>(buffer),
                        CancellationToken.None);
                    string chunk = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    builder.Append(chunk);
                } while (!result.EndOfMessage);

                JsonNode? response = JsonNode.Parse(builder.ToString());
                if (response is not null) return response;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        QqEvents.Logger.Error($"API 请求失败：{json}");
        throw new HttpRequestException();
    }
}