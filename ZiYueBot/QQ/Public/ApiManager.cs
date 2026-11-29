using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace ZiYueBot.QQ.Public;

public static class ApiManager
{
    private static readonly HttpClient Client = new();
    private static int? _lastSequence;
    public static TimeSpan HeartbeatInterval { get; private set; } = TimeSpan.Zero;
    private static string _token = string.Empty;
    private static string _sessionId = string.Empty;
    private static readonly SemaphoreSlim ReconnectLock = new(1, 1);
    private static readonly ConcurrentQueue<JsonNode> BufferedDispatches = new();
    private static bool _heartbeatAcknowledged = true;

    public static async Task ConnectQqPublicAsync()
    {
        await RefreshTokenAsync();
        await ConnectGatewayAsync(resume: false);
        QqPublicHandler.Logger.Info("登录成功");
        _ = QqPublicHandler.Initialize();
    }

    private static async Task RefreshTokenAsync()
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

    }

    private static async Task ConnectGatewayAsync(bool resume)
    {
        using var gatewayRequest = new HttpRequestMessage(HttpMethod.Get, "https://api.bot.qq.com/gateway");
        gatewayRequest.Headers.Add("Authorization", $"QQBot {_token}");
        using HttpResponseMessage gatewayResponse = await Client.SendAsync(gatewayRequest);
        gatewayResponse.EnsureSuccessStatusCode();
        JsonNode gateway = (await JsonNode.ParseAsync(await gatewayResponse.Content.ReadAsStreamAsync()))!;
        string gatewayUrl = gateway["url"]!.GetValue<string>();

        ClientWebSocket socket = ZiYueBot.Instance.ReplaceQqPublicWebSocket();
        await socket.ConnectAsync(new Uri(gatewayUrl), CancellationToken.None);

        JsonNode hello = await ReceiveWebSocketMessage();
        HeartbeatInterval = TimeSpan.FromMilliseconds(
            hello["d"]!["heartbeat_interval"]!.GetValue<int>());

        JsonObject authentication = resume
            ? new JsonObject
            {
                ["op"] = 6,
                ["d"] = new JsonObject
                {
                    ["token"] = $"QQBot {_token}",
                    ["session_id"] = _sessionId,
                    ["seq"] = _lastSequence
                }
            }
            : new JsonObject
        {
            ["op"] = 2,
            ["d"] = new JsonObject
            {
                ["token"] = $"QQBot {_token}",
                ["intents"] = 33554432,
                ["shard"] = new JsonArray(0, 1),
                ["properties"] = new JsonObject()
            }
        };
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(authentication), WebSocketMessageType.Text, true,
            CancellationToken.None);

        JsonNode payload;
        do
        {
            payload = await ReceiveWebSocketMessage();
            if (payload["op"]?.GetValue<int>() == 0 &&
                payload["t"]?.GetValue<string>() is not ("READY" or "RESUMED"))
                BufferedDispatches.Enqueue(payload);
        } while (payload["op"]?.GetValue<int>() != 0 ||
                 (!resume && payload["t"]?.GetValue<string>() != "READY") ||
                 (resume && payload["t"]?.GetValue<string>() != "RESUMED"));

        if (!resume)
            _sessionId = payload["d"]!["session_id"]!.GetValue<string>();
        _heartbeatAcknowledged = true;
    }

    public static async Task ReconnectAsync(bool tryResume = true)
    {
        await ReconnectLock.WaitAsync();
        try
        {
            bool resume = tryResume && !string.IsNullOrEmpty(_sessionId);
            try
            {
                if (!resume)
                {
                    BufferedDispatches.Clear();
                    await RefreshTokenAsync();
                }
                await ConnectGatewayAsync(resume);
                QqPublicHandler.Logger.Info(resume ? "QQ 开放平台会话已恢复" : "QQ 开放平台已重新登录");
            }
            catch when (resume)
            {
                _sessionId = string.Empty;
                _lastSequence = null;
                await RefreshTokenAsync();
                await ConnectGatewayAsync(resume: false);
                QqPublicHandler.Logger.Info("QQ 开放平台会话已重新登录");
            }
        }
        finally
        {
            ReconnectLock.Release();
        }
    }

    public static async Task SendHeartbeat()
    {
        if (!_heartbeatAcknowledged)
            throw new WebSocketException("上一个 QQ 心跳未收到 ACK");

        await ZiYueBot.Instance.QqPublic.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new JsonObject
        {
            ["op"] = 1,
            ["d"] = _lastSequence
        }), WebSocketMessageType.Text, true, CancellationToken.None);
        _heartbeatAcknowledged = false;
    }

    public static void MarkHeartbeatAcknowledged() => _heartbeatAcknowledged = true;


    public static async Task<JsonNode> FetchWebSocketMessage(CancellationToken cancellationToken = default)
    {
        return BufferedDispatches.TryDequeue(out JsonNode? message)
            ? message
            : await ReceiveWebSocketMessage(cancellationToken);
    }

    private static async Task<JsonNode> ReceiveWebSocketMessage(CancellationToken cancellationToken = default)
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

            if (result.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException("QQ 网关关闭了连接");

            var response = JsonNode.Parse(builder.ToString());
            if (response is null) return new JsonObject();
            if (response["s"] is JsonValue sequence && sequence.TryGetValue<int>(out int value))
                _lastSequence = value;
            return response;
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
