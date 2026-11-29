using MySql.Data.MySqlClient;

namespace ZiYueBot.QQ.Public;

public enum OpenIdType
{
    User,
    Group
}

public static class OpenIdMappings
{
    /// <summary>
    /// 当用户第一次使用开放版子悦机器时，该函数会提示用户可以将“开放版”和“纯血版”的数据同步。
    /// <returns>是否为初次调用</returns>
    /// </summary>
    public static async Task<bool> IsUserFirstUse(QqPublicContext context)
    {
        {
            await using MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase();
            await using MySqlCommand command = new MySqlCommand(
                $"SELECT * FROM openid_mappings WHERE openid = '{context.UserOpenId}' AND type = 'user' AND new = FALSE",
                connection);
            await using var reader = await command.ExecuteReaderAsync();
            if (await reader.ReadAsync()) return false;
        }
        await context.SendMessage("""
                                  欢迎使用子悦机器！子悦机器是一个由 子悦解说 开发的，用 C# 编写的 QQ 和 Discord 机器人。
                                  如果您之前使用过“纯血版”子悦机器，可以在私聊中调用 /connect 命令将数据同步。否则，数据将独立储存。
                                  继续调用机器代表您已同意遵守《用户协议》。该消息只会出现一次。
                                  用户协议：https://docs.ziyuebot.cn/tos
                                  """);
        await using MySqlConnection updateConnection = ZiYueBot.Instance.ConnectDatabase();
        await using var update = new MySqlCommand(
            $"UPDATE openid_mappings SET new = FALSE WHERE openid = '{context.UserOpenId}' AND type = 'user'", updateConnection);
        await update.ExecuteNonQueryAsync();
        return true;
    }

    /// <summary>
    /// 将 openid (string) 转换为子悦机器内部接受的 userid (bigint)
    /// 如果用户已经把“开放版”和“纯血版”的数据同步，那么这个函数会返回真正的 QQ 号。
    /// 反之，该函数会返回一个负的自增 id。
    /// </summary>
    public static async Task<long> MappingOpenId(string openId, OpenIdType type)
    {
        string sqlType = type == OpenIdType.User ? "user" : "group";
        await using MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase();
        await using MySqlCommand command = new(
            $"SELECT * FROM openid_mappings WHERE openid = '{openId}' AND type = '{sqlType}'",
            connection);
        await using (MySqlDataReader reader = command.ExecuteReader())
        {
            if (await reader.ReadAsync()) return reader.GetInt64("id");
        }
        await using var insert = new MySqlCommand($"""
                                       INSERT IGNORE INTO openid_mappings (openid, type, id)
                                       SELECT'{openId}', '{sqlType}', LEAST(COALESCE(MIN(id), 0) - 1, -1)
                                       FROM openid_mappings;

                                       SELECT id FROM openid_mappings WHERE openid = '{openId}' AND type = '{sqlType}';
                                       """, connection);
        return Convert.ToInt64(await insert.ExecuteScalarAsync());
    }
}
