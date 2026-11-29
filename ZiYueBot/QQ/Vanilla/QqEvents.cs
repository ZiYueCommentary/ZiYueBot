using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using log4net;
using ZiYueBot.Core;
using ZiYueBot.General;
using ZiYueBot.Utils;

namespace ZiYueBot.QQ.Vanilla;

public static class QqEvents
{
    internal static readonly ILog Logger = LogManager.GetLogger("QQ 消息解析");

    public static async Task Initialize()
    {
        while (ZiYueBot.Instance.QqVanillaEvent.State == WebSocketState.Open)
        {
            try
            {
                var buffer = ArrayPool<byte>.Shared.Rent(4096);
                StringBuilder builder = new StringBuilder();
                WebSocketReceiveResult result;
                do
                {
                    result = await ZiYueBot.Instance.QqVanillaEvent.ReceiveAsync(new ArraySegment<byte>(buffer),
                        CancellationToken.None);
                    string chunk = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    builder.Append(chunk);
                } while (!result.EndOfMessage);

                JsonNode? message = JsonNode.Parse(builder.ToString());
                uint userId = message!["user_id"]!.GetValue<uint>();

                // 检查云瓶星标
                if (message["notice_type"]?.ToString() == "group_msg_emoji_like" &&
                    message["sub_type"]!.GetValue<string>() == "add")
                {
                    string emoji = message["likes"]![0]!["emoji_id"]!.ToString();
                    if (emoji is "128077" or "76")
                    {
                        JsonNode response = await QqVanillaContext.SendApiRequest(new JsonObject
                        {
                            ["action"] = "get_msg",
                            ["params"] = new JsonObject
                            {
                                ["message_id"] = message["message_id"]!.GetValue<long>().ToString()
                            }
                        });
                        MessageChain chain = Parser.ParseMessage(response["data"]!["message"]!, out _);
                        long authorUserId = response["data"]!["user_id"]!.GetValue<long>();
                        QqVanillaContext context = new QqVanillaContext(EventType.GroupMessage, "", userId,
                            response["data"]!["group_id"]!.GetValue<uint>());
                        if (authorUserId != ZiYueBot.Instance.QqVanillaUserId) continue;
                        Match match = Stargazers.StargazerRegex().Match(chain.ToString().FirstLine());
                        if (match.Success)
                        {
                            string stargazer = Stargazers.AddStargazer(userId,
                                await context.FetchUserName(userId),
                                int.Parse(match.Groups[1].Value), true);
                            if (!string.IsNullOrEmpty(stargazer)) await context.SendMessage(stargazer);
                        }
                    }

                    continue;
                }

                // 一般消息
                if (message["message_type"] is null) continue;

                switch (message["message_type"]!.ToString())
                {
                    case "private":
                    {
                        QqVanillaContext vanillaContext = new QqVanillaContext(EventType.DirectMessage,
                            message["sender"]!["nickname"]!.GetValue<string>(), userId,
                            message["user_id"]!.GetValue<uint>());
                        _ = EventHandler(vanillaContext, message["message"]!);
                        break;
                    }
                    case "group":
                    {
                        QqVanillaContext vanillaContext = new QqVanillaContext(EventType.GroupMessage,
                            message["sender"]!["nickname"]!.GetValue<string>(), userId,
                            message["group_id"]!.GetValue<uint>());
                        _ = EventHandler(vanillaContext, message["message"]!);
                        break;
                    }
                }
            }
            catch (NullReferenceException)
            {
            }
            catch (Exception e)
            {
                Logger.Error(e.Message, e);
            }
        }
    }

    /// <summary>
    /// 处理 QQ 消息。
    /// </summary>
    private static async Task EventHandler(QqVanillaContext context, JsonNode node)
    {
        try
        {
            MessageChain chain = Parser.ParseMessage(node, out MessageChain? forwardMessage, context);

            // 以下为 SnowLuma 回复消息结构的特殊处理
            if (forwardMessage is not null && chain.First() is PingMessageEntity && chain.Count > 2)
            {
                chain.RemoveAt(0);
                chain.RemoveAt(0);
            }
            //

            if (chain.IsEmpty() || chain.ToString(context) == "/") return;
            if (node.AsArray()[0]!["type"]!.GetValue<string>() == "image" && PicFace.Users.Contains(context.UserId))
            {
                string url = node.AsArray()[0]!["data"]!["url"]!.GetValue<string>();
                await context.SendMessage([new ImageMessageEntity(url, ""), new TextMessageEntity(url)]);
                PicFace.Users.Remove(context.UserId);
                PicFace.Logger.Info($"{context.UserName} 的表情转图片已完成：{url}");
                return;
            }

            bool explicitInvoke = false; // 影响未找到命令时，是否输出找不到命令的提示

            // 下面这一段是对 QQ 官方机器人调用方式的兼容。
            // 因为 QQ 官方机器人的调用，必须以 @机器人 为开头，否则无效。
            // 有一些人会用这种格式调用子悦机器，所以顺手兼容一下。
            if (chain.Count > 1 && chain[0] is PingMessageEntity ping && ping.UserId == ZiYueBot.Instance.QqVanillaUserId &&
                chain[1] is TextMessageEntity text)
            {
                chain.RemoveAt(0);
                chain[0] = new TextMessageEntity(text.Text.TrimStart());
                explicitInvoke = true;
            }

            if (chain[0] is not TextMessageEntity line) return;

            string commandName =
                line.Text.Contains(' ') ? line.Text[..line.Text.IndexOf(' ')] : line.Text;
            explicitInvoke = commandName.StartsWith('/') || explicitInvoke;
            commandName = commandName.TrimStart('/');

            if (Commands.GetCommand(Platform.QqVanilla, commandName) is null)
            {
                if (Commands.CheckAlias(commandName, out string prompt))
                {
                    await context.SendMessage($"命令未找到，你是否在找 /{prompt}？");
                    return;
                }

                if (explicitInvoke)
                {
                    await context.SendMessage("未知命令。请使用 /help 查看命令列表。");
                }
                return;
            }

            chain.RemoveAt(0);
            if (line.Text.Contains(' ') && line.Text.IndexOf(' ') != line.Text.Length - 1)
                chain.Insert(0, new TextMessageEntity(line.Text[(line.Text.IndexOf(' ') + 1)..]));
            if (chain.IsEmpty() && forwardMessage is not null) chain = forwardMessage;

            if (await Commands.CheckBlacklist(context, commandName)) return;
            await Commands.CheckPenalty(context, context.UserId);

            if (commandName.Contains("云瓶") && forwardMessage is not null)
            {
                await context.SendMessage("使用云瓶命令时不可回复消息！");
                return;
            }

            Command command = Commands.GetCommand(Platform.QqVanilla, commandName)!;
            if (context.EventType == EventType.GroupMessage)
            {
                Command.UpdateGroupInvokeRecords(context.SourceUni, command.Id)
                    .Forget(ex => Logger.Error("群聊命令调用记录更新失败", ex));
            }

            try
            {
                await command.Invoke(context, chain);
            }
            catch (Exception ex)
            {
                Logger.Error(ex.Message, ex);
                Logger.Debug(node.ToJsonString());
                await context.SendMessage("命令内部错误。");
            }
        }
        catch (HttpRequestException)
        {
            await context.SendMessage("与 QQ 通讯失败。");
            await ZiYueBot.Instance.ReconnectQqWebSocketAsync();
            Logger.Info("已重新建立与 QQ 的连接");
        }
        catch (Exception ex)
        {
            Logger.Error(ex.Message, ex);
            Logger.Debug(node.ToJsonString());
            await context.SendMessage("命令解析错误。");
        }
    }
}
