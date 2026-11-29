using MySql.Data.MySqlClient;
using System.Text.Json;
using ZiYueBot.General;
using ZiYueBot.Harmony;
using ZiYueBot.Management;

namespace ZiYueBot.Core;

using System.Diagnostics.CodeAnalysis;

/// <summary>
/// 命令管理相关。
/// </summary>
public static class Commands
{
    public static readonly Dictionary<string, Command> RegisteredCommands = [];
    private static readonly Dictionary<string, string> AliasMap = [];

    private static void RegisterCommand(Command command)
    {
        RegisteredCommands[command.Id] = command;
    }

    public static Command? GetCommand(Platform platform, string name)
    {
        if (!RegisteredCommands.TryGetValue(name, out Command? value)) return null;
        Platform[] supportedPlatform = value.SupportedPlatform;
        return supportedPlatform.Contains(platform) || supportedPlatform.Contains(Platform.Management)
            ? value : null;
    }

    public static bool TryGetCommand(Platform platform, string name, [MaybeNullWhen(false)] out Command command)
    {
        if (!RegisteredCommands.TryGetValue(name, out command))
        {
            command = null;
            return false;
        }

        Platform[] supportedPlatform = command.SupportedPlatform;

        return supportedPlatform.Contains(platform) || supportedPlatform.Contains(Platform.Management);
    }

    /// <summary>
    /// 检查用户是否被禁止调用特定命令，或被禁止调用子悦机器。如果被禁止，则让机器发送封禁消息。
    /// </summary>
    /// <returns>是否在黑名单内</returns>
    public static async Task<bool> CheckBlacklist(Context context, string command)
    {
        await using MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase();
        await using MySqlCommand sqlCommand = new MySqlCommand(
            "SELECT * FROM blacklists WHERE userid = @userid AND command = @command",
            connection);

        sqlCommand.Parameters.AddWithValue("@userid", context.UserId);
        sqlCommand.Parameters.AddWithValue("@command", "all");
        await using (MySqlDataReader reader = sqlCommand.ExecuteReader())
        {
            if (reader.Read())
            {
                await context.SendMessage($"""
                                           您已被禁止使用子悦机器！
                                           时间：{reader.GetDateTime("time"):yyyy年MM月dd日 HH:mm:ss}
                                           原因：{reader.GetString("reason")}
                                           用户协议：https://docs.ziyuebot.cn/tos.html
                                           """);
                return true;
            }
        }

        sqlCommand.Parameters.Clear();
        sqlCommand.Parameters.AddWithValue("@userid", context.UserId);
        sqlCommand.Parameters.AddWithValue("@command", command);
        await using (MySqlDataReader reader = sqlCommand.ExecuteReader())
        {
            if (!reader.Read()) return false;
            await context.SendMessage($"""
                                       您已被禁止使用该命令！
                                       时间：{reader.GetDateTime("time"):yyyy年MM月dd日 HH:mm:ss}
                                       原因：{reader.GetString("reason")}
                                       用户协议：https://docs.ziyuebot.cn/tos.html
                                       """);
            return true;
        }
    }

    public static async Task CheckPenalty(Context context, long userId)
    {
        int? penaltyId = null;
        string? notice = null;
        await using (MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase())
        await using (MySqlCommand sqlCommand = new MySqlCommand(
                         $"SELECT * FROM penalty WHERE userid = {userId} AND removed = false AND already_read = false",
                         connection))
        await using (MySqlDataReader reader = sqlCommand.ExecuteReader())
        {
            if (!reader.Read()) return;
            penaltyId = reader.GetInt32("id");
            notice = $"""
                      您已被记过！
                      时间：{reader.GetDateTime("created_at"):yyyy年MM月dd日}
                      原因：{reader.GetString("reason")}
                      备注：{(reader.IsDBNull(reader.GetOrdinal("remark")) ? "无" : reader.GetString("remark"))}
                      该消息只会出现一次。
                      """;
        }

        await context.SendMessage(notice!);
        await using MySqlConnection updateConnection = ZiYueBot.Instance.ConnectDatabase();
        await using MySqlCommand update = new MySqlCommand(
            $"UPDATE penalty SET already_read = true WHERE id = {penaltyId}", updateConnection);
        await update.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// 检查给定的命令名是否是别名，如果是则返回真实命令名。
    /// </summary>
    /// <param name="commandName">要检查的命令名或别名</param>
    /// <param name="prompt">输出的真实命令名</param>
    /// <returns>如果找到对应的命令则返回true，否则返回false</returns>
    public static bool CheckAlias(string commandName, out string prompt)
    {
        prompt = commandName;

        if (RegisteredCommands.ContainsKey(commandName))
        {
            prompt = commandName;
            return false;
        }

        if (!AliasMap.TryGetValue(commandName, out string? realCommand)) return false;
        prompt = realCommand;
        return true;
    }

    /// <summary>
    /// 注册命令。
    /// </summary>
    public static void Initialize()
    {
        // 鸿蒙命令
        RegisterCommand(new Jrrp());
        RegisterCommand(new Hitokoto());
        RegisterCommand(new Ask());
        RegisterCommand(new About());
        RegisterCommand(new BaLogo());
        RegisterCommand(new Quotations());
        RegisterCommand(new Xibao());
        RegisterCommand(new Beibao());
        RegisterCommand(new StartRevolver());
        RegisterCommand(new Shooting());
        RegisterCommand(new Rotating());
        RegisterCommand(new RestartRevolver());
        // 一般命令
        RegisterCommand(new Help());
        RegisterCommand(new PicFace());
        RegisterCommand(new ThrowDriftbottle());
        RegisterCommand(new PickDriftbottle());
        RegisterCommand(new RemoveDriftbottle());
        RegisterCommand(new ListDriftbottle());
        RegisterCommand(new AddStargazer());
        RegisterCommand(new RemoveStargazer());
        RegisterCommand(new ListStargazer());
        RegisterCommand(new ThrowStraitbottle());
        RegisterCommand(new PickStraitbottle());
        RegisterCommand(new ListStraitbottle());
        RegisterCommand(new Win());
        RegisterCommand(new Chat());
        RegisterCommand(new Draw());
        RegisterCommand(new Stat());
        RegisterCommand(new FetchPenalty());
        // 管理命令
        RegisterCommand(new Sudo());
        RegisterCommand(new Penalty());
        RegisterCommand(new PublicPenalty());
        RegisterCommand(new Shutdown());
        RegisterCommand(new Connect());

        LoadAliases();
    }

    /// <summary>
    /// 从 resources/alias.json 文件加载命令别名。
    /// </summary>
    private static void LoadAliases()
    {
        string aliasFilePath = Path.Combine("resources", "alias.json");
        if (!File.Exists(aliasFilePath))
        {
            return;
        }

        string jsonContent = File.ReadAllText(aliasFilePath);
        Dictionary<string, string[]>? aliasData = JsonSerializer.Deserialize<Dictionary<string, string[]>>(jsonContent);

        foreach ((string command, string[] aliases) in aliasData!)
        {
            if (!RegisteredCommands.ContainsKey(command))
            {
                continue;
            }

            foreach (string alias in aliases)
            {
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    AliasMap.TryAdd(alias, command);
                }
            }
        }
    }
}
