using log4net;
using MySql.Data.MySqlClient;
using ZiYueBot.Core;
using ZiYueBot.Discord;
using ZiYueBot.QQ.Vanilla;

namespace ZiYueBot.General;

public class FetchPenalty : Command
{
    private static readonly ILog Logger = LogManager.GetLogger("查询记过");

    public override string Id => "查询记过";
    public override string Name => "查询记过";
    public override string Summary => "查询指定用户的记过数据";

    public override string Description => """
                                          /查询记过 [user]
                                          查询一个用户在全局和本群的记过数据。“user”是一个可选参数，留空默认为自己。
                                          频率限制：每次调用间隔 10 分钟。
                                          在线文档：https://docs.ziyuebot.cn/general/fetch-penalty
                                          """;

    public override async Task Invoke(Context context, MessageChain arg)
    {
        if (arg.Count > 0 && arg[0].Type != MessageEntityType.Ping)
        {
            await context.SendMessage("参数无效，使用“/help 查询记过”查看命令用法。");
            return;
        }

        if (!this.TryPassRateLimit(context))
        {
            await context.SendMessage("频率已达限制（10 分钟 1 条；赞助者 5 分钟 1 条）");
            return;
        }

        Logger.Info($"调用者：{context.UserName} ({context.UserId})，参数：{arg.Flatten()}");
        _ = UpdateInvokeRecords(context.UserId);

        long userId = arg.Count > 0 ? ((PingMessageEntity)arg[0]).UserId : context.UserId;
        ulong channelId = context is QqVanillaContext qq ? qq.SourceUni : ((DiscordContext)context).Socket.GuildId!.Value;
        int penaltyCount = 0;
        string penalty = "\n";
        await using (MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase())
        await using (MySqlCommand query = new MySqlCommand(
                         $"SELECT * FROM penalty WHERE userid = {userId} AND removed = false",
                         connection))
        {
            await using MySqlDataReader reader = query.ExecuteReader();
            while (reader.Read())
            {
                penalty += $"- 时间：{reader.GetDateTime("created_at"):yyyy年MM月dd日}，原因：{reader.GetString("reason")}\n";
                penaltyCount++;
            }
        }

        penalty = penalty[..^1];

        int publicPenaltyCount = 0;

        await using (MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase())
        await using (MySqlCommand query = new MySqlCommand(
                         $"SELECT (SELECT COUNT(*) FROM penalty_public WHERE userid = {userId} AND channel_id = {channelId} AND removed = false) AS public_penalties",
                         connection))
        {
            await using MySqlDataReader reader = query.ExecuteReader();
            while (reader.Read())
            {
                publicPenaltyCount = reader.GetInt32("public_penalties");
            }
        }

        string publicPenalty = "\n";
        if (publicPenaltyCount <= 50)
        {
            await using (MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase())
            await using (MySqlCommand query = new MySqlCommand(
                             $"SELECT * FROM penalty_public WHERE userid = {userId} AND channel_id = {channelId} AND removed = false",
                             connection))
            {
                await using MySqlDataReader reader = query.ExecuteReader();
                while (reader.Read())
                {
                    publicPenalty +=
                        $"- 时间：{reader.GetDateTime("created_at"):yyyy年MM月dd日}，原因：{reader.GetString("reason")}\n";
                }
            }

            publicPenalty = publicPenalty[..^1];
        }

        await context.SendMessage($"""
                                   {context.FetchUserName(userId).Result} ({userId}) 的记过数据统计：
                                   {(penaltyCount == 0 ? "该用户没有全局记过记录" : $"该用户共有全局记过 {penaltyCount} 条{penalty}")}
                                   {(publicPenaltyCount == 0 ? "该用户没有本群记过记录" : $"该用户共有本群记过 {publicPenaltyCount} 条{publicPenalty}")}
                                   {(publicPenaltyCount > 50 ? "- 本群记过过多，请查看网页版完整数据。" : "")}
                                   网页数据：https://www.ziyuebot.cn/public_penalty.php?id={userId}&expand={channelId}
                                   """);
    }

    public override TimeSpan GetRateLimit(Context context)
    {
        return context.IsSponsor ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(10);
    }
}
