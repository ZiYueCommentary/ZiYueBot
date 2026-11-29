using MySql.Data.MySqlClient;

namespace ZiYueBot.Core;

/// <summary>
/// 特权，管理系统的一部分。
/// </summary>
[Flags]
public enum Privilege : long
{
    RemoveDriftbottle = 0b1,
    BypassRateLimit = 0b10,
    BypassDrawLimitation = 0b100,
    BypassDriftbottleQueue = 0b1000,
    CreatePenalty = 0b10000,
    ShutdownService = 0b100000,
}

public static class Privileged
{
    public static long GetPrivilege(long userId)
    {
        using MySqlConnection connection = ZiYueBot.Instance.ConnectDatabase();
        using MySqlCommand command = new MySqlCommand($"SELECT * FROM privileges WHERE userid = {userId}",
            connection);
        using MySqlDataReader reader = command.ExecuteReader();
        return reader.Read() ? reader.GetInt64("flags") : 0;
    }

    public static bool HasPrivilege(long userId, Privilege privileges)
    {
        long privileged = GetPrivilege(userId);
        return (privileged & (long)privileges) != 0;
    }
}
