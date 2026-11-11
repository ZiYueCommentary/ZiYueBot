using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace ZiYueBot.QQ.Public;

public static class ApiManager
{
    private static readonly HttpClient Client = new();
    private static int _lastMessageId;
    public static TimeSpan HeartbeatInterval { get; private set; } = TimeSpan.Zero;
    private static string _token = string.Empty;
    private static string _sessionId = string.Empty;

    public static async Task ConnectQqPublicAsync()
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "https://api.bot.qq.com/app/getAppAccessToken");
        request.Headers.Add("Accept", "application/json");
        var jsonContent = new JsonObject
        {
            ["appId"] = ZiYueBot.Instance.Config.QqPublicAppId,
            ["clientSecret"] = ZiYueBot.Instance.Config.QqPublicAppSecret
        };
        using var content = new StringContent(jsonContent.ToJsonString(), Encoding.UTF8, "application/json");
        request.Content = content;
        using HttpResponseMessage response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var result = await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync());
        _token = result!["access_token"]!.GetValue<string>();

        await ZiYueBot.Instance.QqPublic.ConnectAsync(new Uri("wss://api.bot.qq.com/websocket/"), CancellationToken.None);

        HeartbeatInterval = TimeSpan.FromMilliseconds(
                (await FetchWebSocketMessage())["d"]!["heartbeat_interval"]!.GetValue<int>() - 1000);

        await ZiYueBot.Instance.QqPublic.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["op"] = 2,
            ["d"] = new JsonObject
            {
                ["token"] = $"QQBot {_token}",
                ["intents"] = 33554432,
                ["shard"] = new JsonArray(0, 1),
                ["properties"] = new JsonObject()
            }
        }), WebSocketMessageType.Text, true, CancellationToken.None);

        JsonNode payload = await FetchWebSocketMessage();
        _sessionId = payload["d"]!["session_id"]!.GetValue<string>();
        QqPublicHandler.Logger.Info("登录成功");
        _ = QqPublicHandler.Initialize();
    }

    public static async Task TryResumeWebSocket()
    {
        await ZiYueBot.Instance.QqPublic.ConnectAsync(new Uri("wss://api.bot.qq.com/websocket/"), CancellationToken.None);
        
        await ZiYueBot.Instance.QqPublic.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["op"] = 6,
            ["d"] = new JsonObject
            {
                ["token"] = $"QQBot {_token}",
                ["session_id"] = _sessionId,
                ["seq"] = _lastMessageId
            }
        }), WebSocketMessageType.Text, true, CancellationToken.None);

        do
        {
            JsonNode resume = await FetchWebSocketMessage();
            if (resume["op"]!.GetValue<int>() == 0) break;
        } while (true);
    }

    public static async Task SendHeartbeat()
    {
        await ZiYueBot.Instance.QqPublic.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["op"] = 1,
            ["d"] = _lastMessageId
        }), WebSocketMessageType.Text, true, CancellationToken.None);
    }


    public static async Task<JsonNode> FetchWebSocketMessage(CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            StringBuilder builder = new();
            WebSocketReceiveResult result;
            do
            {
                result = await ZiYueBot.Instance.QqPublic.ReceiveAsync(new ArraySegment<byte>(buffer),
                    cancellationToken);
                string chunk = Encoding.UTF8.GetString(buffer, 0, result.Count);
                builder.Append(chunk);
            } while (!result.EndOfMessage);

            var response = JsonNode.Parse(builder.ToString());
            if (response is null) return new JsonObject();
            _lastMessageId = response["s"]?.GetValue<int>() ?? 0;
            return response;
        }
        catch (JsonException)
        {
            QqPublicHandler.Logger.Warn("WebSocket 断开了连接");
            await TryResumeWebSocket();
            return new JsonObject();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }


    public static async Task<JsonNode> SendApiRequest(string url, JsonObject parameters)
    {
        return await SendApiRequest(url, parameters, HttpMethod.Post);
    }
    
    public static async Task<JsonNode> SendApiRequest(string url, JsonObject parameters, HttpMethod method)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            using HttpRequestMessage request = new(method, $"https://api.bot.qq.com{url}");
            request.Headers.Add("Accept", "application/json");
            request.Headers.Add("Authorization", $"QQBot {_token}");
            using StringContent content = new(parameters.ToJsonString(), Encoding.UTF8, "application/json");
            request.Content = content;
            using HttpResponseMessage response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await JsonNode.ParseAsync(await response.Content.ReadAsStreamAsync()) ?? new JsonObject();
        }   
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}