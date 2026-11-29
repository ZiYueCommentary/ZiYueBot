using System.Collections.Concurrent;
using log4net;
using MySql.Data.MySqlClient;
using ZiYueBot.Core;
using ZiYueBot.QQ.Public;
using ZiYueBot.QQ.Vanilla;

namespace ZiYueBot.Management;

public class Connect : Command
{
    private static readonly ILog Logger = LogManager.GetLogger("同步数据");
    
    public override string Id => "connect";
    public override string Name => "同步数据";
    public override string Summary => "同步 QQ “纯血版”与“开放版”的数据";

    public override string Description => """

                                          """;

    public override Platform[] SupportedPlatform => [Platform.Management];
    private static readonly ConcurrentDictionary<string, PendingConnection> Otp = new();
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(5);

    public override async Task Invoke(Context context, MessageChain arg)
    {
        _ = UpdateInvokeRecords(context.UserId);
        
        switch (context)
        {
            case QqPublicContext when context.EventType == EventType.GroupMessage:
                await context.SendMessage("请在私聊中调用此命令。");
                return;
            case QqPublicContext publicContext:
            {
                string otp = CreateOtp(publicContext.UserOpenId);
                await context.SendMessage($"""
                                           该命令将协助您将“纯血版”与“开放版”的数据同步。继续该流程意味着您原有的“开放版”数据将被丢弃。
                                           验证码 5 分钟内有效，请勿透露给他人。
                                           请用纯血版子悦机器调用此命令：/connect {otp}
                                           """);
                Logger.Info($"{publicContext.UserOpenId} ({publicContext.UserId}) 请求同步数据，验证码：{otp}");
                return;
            }
            case QqVanillaContext when arg.Count < 1:
                await context.SendMessage("参数数量不足。请先在“开放版”中调用此命令。");
                return;
            case QqVanillaContext vanillaContext when TryConsumeOtp(arg[0].ToString(context), out string? openId):
            {
                await using MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase();
                await using MySqlCommand command = new($"""
                                            SET @old_id = NULL;

                                            UPDATE openid_mappings SET id = {vanillaContext.UserId} 
                                            WHERE openid = '{openId}' AND type = 'user'
                                            AND (@old_id := id) IS NOT NULL;

                                            SELECT @old_id AS old_id;
                                            """, connection);
                await using MySqlDataReader reader = command.ExecuteReader();
                if (reader.Read())
                {
                    await context.SendMessage("同步成功！");
                    Logger.Info($"同步成功：{vanillaContext.UserId} - {openId}，原 OpenID 对应：{reader.GetInt64("old_id")}");
                }
                else
                {
                    await context.SendMessage("连接时出现错误。");
                }

                return;
            }
            case QqVanillaContext:
                await context.SendMessage("找不到对应的同步请求。请先在“开放版”中调用此命令。");
                break;
        }
    }

    private static string CreateOtp(string openId)
    {
        RemoveExpiredOtps();

        for (int attempt = 0; attempt < 10; attempt++)
        {
            string otp = Random.Shared.Next(0, 1000000).ToString("D6");
            if (Otp.TryAdd(otp, new PendingConnection(openId, DateTimeOffset.UtcNow.Add(OtpLifetime))))
                return otp;
        }

        throw new InvalidOperationException("当前没有可用的验证码，请稍后重试。");
    }

    private static bool TryConsumeOtp(string otp, out string? openId)
    {
        openId = null;
        if (!Otp.TryRemove(otp, out PendingConnection? pending)) return false;
        if (pending.ExpiresAt <= DateTimeOffset.UtcNow) return false;

        openId = pending.OpenId;
        return true;
    }

    private static void RemoveExpiredOtps()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (KeyValuePair<string, PendingConnection> entry in Otp)
        {
            if (entry.Value.ExpiresAt <= now)
                Otp.TryRemove(new KeyValuePair<string, PendingConnection>(entry.Key, entry.Value));
        }
    }

    private sealed record PendingConnection(string OpenId, DateTimeOffset ExpiresAt);
}
