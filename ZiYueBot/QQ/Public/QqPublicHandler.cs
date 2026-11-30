using System.Net.WebSockets;
using System.Diagnostics;
using System.Text.Json.Nodes;
using log4net;
using ZiYueBot.Core;
using ZiYueBot.Utils;

namespace ZiYueBot.QQ.Public;

public abstract class QqPublicHandler
{
    internal static readonly ILog Logger = LogManager.GetLogger("QQ 开放版消息解析");

    public static async Task Initialize()
    {
        var heartbeatTimer = Stopwatch.StartNew();
        Task<JsonNode>? pendingMessage = null;
        while (ZiYueBot.Instance.QqPublic.State == WebSocketState.Open)
        {
            try
            {
                #region ChatGPT 生成的心跳逻辑，我看不懂。

                TimeSpan timeUntilHeartbeat = ApiManager.HeartbeatInterval - heartbeatTimer.Elapsed;
                if (timeUntilHeartbeat <= TimeSpan.Zero)
                {
                    await ApiManager.SendHeartbeat();
                    heartbeatTimer.Restart();
                    continue;
                }

                pendingMessage ??= ApiManager.FetchWebSocketMessage();
                var completedTask = await Task.WhenAny(pendingMessage, Task.Delay(timeUntilHeartbeat));
                if (completedTask != pendingMessage)
                {
                    await ApiManager.SendHeartbeat();
                    heartbeatTimer.Restart();
                    continue;
                }

                #endregion

                JsonNode message;
                try
                {
                    message = await pendingMessage;
                }
                catch (WebSocketException ex)
                {
                    Logger.Warn("QQ WebSocket 已断开，尝试恢复会话。", ex);
                    pendingMessage = null;
                    await ApiManager.ReconnectAsync();
                    heartbeatTimer.Restart();
                    continue;
                }

                pendingMessage = null;

                int opcode = message["op"]?.GetValue<int>() ?? -1;
                switch (opcode)
                {
                    case 11:
                        ApiManager.MarkHeartbeatAcknowledged();
                        continue;
                    case 1:
                        await ApiManager.SendHeartbeat();
                        heartbeatTimer.Restart();
                        continue;
                    case 7 or 9:
                        await ApiManager.ReconnectAsync(tryResume: opcode == 7);
                        heartbeatTimer.Restart();
                        continue;
                }

                if (opcode != 0) continue;

                // Logger.Debug(message.ToJsonString());

                switch (message["t"]!.ToString())
                {
                    case "C2C_MESSAGE_CREATE":
                    {
                        var userOpenId = message["d"]!["author"]!["user_openid"]!.GetValue<string>();
                        var userName = "[未知用户]";
                        try
                        {
                            var userInfo = await ApiManager.SendApiRequest($"/v2/users/{userOpenId}/info",
                                new JsonObject(), HttpMethod.Get);
                            var nick = userInfo["username"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(nick)) userName = nick;
                        }
                        catch (Exception ex)
                        {
                            Logger.Warn($"获取用户 {userOpenId} 的昵称失败。", ex);
                        }

                        var context = new QqPublicContext(
                            EventType.DirectMessage, userOpenId, 
                            await OpenIdMappings.MappingOpenId(userOpenId, OpenIdType.User),
                            userName,
                            userOpenId, message["d"]!["id"]!.GetValue<string>(), message["d"]!["mentions"]);
                        _ = EventHandler(context, message["d"]!);
                        break;
                    }
                    case "GROUP_AT_MESSAGE_CREATE" or "GROUP_MESSAGE_CREATE":
                    {
                        var userOpenId = message["d"]!["author"]!["member_openid"]!.GetValue<string>();
                        var context = new QqPublicContext(
                            EventType.GroupMessage, userOpenId,
                            await OpenIdMappings.MappingOpenId(userOpenId, OpenIdType.User),
                            message["d"]!["author"]!["username"]!.GetValue<string>(),
                            message["d"]!["group_openid"]!.GetValue<string>(),
                            message["d"]!["id"]!.GetValue<string>(), message["d"]!["mentions"]);
                        _ = EventHandler(context, message["d"]!);
                        break;
                    }
                }
            }
            catch (WebSocketException ex)
            {
                Logger.Warn("QQ WebSocket 保活失败，尝试恢复会话。", ex);
                pendingMessage = null;
                await ApiManager.ReconnectAsync();
                heartbeatTimer.Restart();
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

    private static async Task EventHandler(QqPublicContext context, JsonNode data)
    {
        try
        {
            MessageChain chain = Parser.ParseMessage(data, out string? forwardMessage);

            if (chain.IsEmpty() || chain.ToString(context) == "/") return;

            bool explicitInvoke = false; // 影响未找到命令时，是否输出找不到命令的提示
            if (chain[0] is PingMessageEntity ping &&
                ping.UserId == await OpenIdMappings.MappingOpenId(Parser.BotOpenId, OpenIdType.User))
            {
                chain.RemoveAt(0);
                explicitInvoke = true;
            }
            if (chain[0] is not TextMessageEntity textMessageEntity) return;
            string line = textMessageEntity.Text.TrimStart();
            string commandName = line.Contains(' ') ? line[..line.IndexOf(' ')] : line;
            explicitInvoke = commandName.StartsWith('/') || explicitInvoke;
            commandName = commandName.TrimStart('/');

            if (Commands.GetCommand(Platform.QqPublic, commandName) is null)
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

            if (await OpenIdMappings.IsUserFirstUse(context)) return;

            chain.RemoveAt(0);
            if (line.Contains(' ') && line.IndexOf(' ') != line.Length - 1)
                chain.Insert(0, new TextMessageEntity(line[(line.IndexOf(' ') + 1)..]));
            if (chain.IsEmpty() && forwardMessage is not null) chain = [new TextMessageEntity(forwardMessage)];

            if (await Commands.CheckBlacklist(context, commandName)) return;
            await Commands.CheckPenalty(context, context.UserId);

            Command command = Commands.GetCommand(Platform.QqPublic, commandName)!;
            if (context.EventType == EventType.GroupMessage)
            {
                // 群 ID 映射需在命令执行前完成，避免与命令内部的映射并发插入同一 OpenID
                try
                {
                    long groupId = await ContextUtils.GetChannelId(context);
                    Command.UpdateGroupInvokeRecords(groupId, command.Id)
                        .Forget(ex => Logger.Error("群聊命令调用记录更新失败", ex));
                }
                catch (Exception ex)
                {
                    Logger.Error("群聊命令调用记录更新失败", ex);
                }
            }

            try
            {
                await command.Invoke(context, chain);
            }
            catch (Exception ex)
            {
                Logger.Error(ex.Message, ex);
                // Logger.Debug(node.ToJsonString());
                await context.SendMessage("命令内部错误。");
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex.Message, ex);
            // Logger.Debug(node.ToJsonString());
            await context.SendMessage("命令解析错误。");
        }
    }
}
