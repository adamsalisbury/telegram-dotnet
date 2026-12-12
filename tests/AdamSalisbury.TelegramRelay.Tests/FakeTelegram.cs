using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AdamSalisbury.TelegramRelay.Tests;

/// <summary>
/// An in-memory Bot API. Records every call, answers sendMessage with sequential message ids,
/// and serves queued updates to getUpdates, honouring offsets.
/// </summary>
internal sealed class FakeTelegram : HttpMessageHandler
{
    public const string Token = "123456:TEST-token-value";
    public const long OwnerChatId = 4242;
    public const long StrangerChatId = 9999;

    private readonly ConcurrentQueue<JsonObject> _updates = new();
    private readonly ConcurrentQueue<(string Method, Func<JsonObject, string?> Respond)> _overrides = new();
    private readonly ConcurrentQueue<(string Method, Exception Exception)> _faults = new();
    private long _nextMessageId = 100;
    private int _activeGetUpdates;
    private int _maxConcurrentGetUpdates;
    private long _nextUpdateId;

    public ConcurrentQueue<(string Method, JsonObject Body)> Calls { get; } = new();

    /// <summary>Raised after each sendMessage, with the message id Telegram "assigned".</summary>
    public event Action<long>? MessageSent;

    public long UnixNow { get; set; } = 1_700_000_000;

    /// <summary>The most getUpdates calls that were ever in flight at once.</summary>
    public int MaxConcurrentGetUpdates => Volatile.Read(ref _maxConcurrentGetUpdates);

    /// <summary>Makes the next call to <paramref name="method"/> throw <paramref name="exception"/>, as a faulty HTTP handler would.</summary>
    public void ThrowOnce(string method, Exception exception)
    {
        _faults.Enqueue((method, exception));
    }

    public IEnumerable<JsonObject> CallsTo(string method)
    {
        return Calls.Where(c => c.Method == method).Select(c => c.Body);
    }

    /// <summary>Makes the next call to <paramref name="method"/> return <paramref name="responseJson"/> instead of the default.</summary>
    public void RespondOnce(string method, string responseJson)
    {
        _overrides.Enqueue((method, _ => responseJson));
    }

    public void EnqueueText(long chatId, string text, long? replyToMessageId = null, long? date = null)
    {
        var message = new JsonObject
        {
            ["message_id"] = Interlocked.Increment(ref _nextMessageId),
            ["from"] = new JsonObject { ["id"] = chatId, ["is_bot"] = false, ["first_name"] = "Owner", ["username"] = "owner" },
            ["chat"] = new JsonObject { ["id"] = chatId, ["type"] = "private" },
            ["date"] = date ?? UnixNow,
            ["text"] = text
        };

        if (replyToMessageId is long replyTo)
        {
            message["reply_to_message"] = new JsonObject
            {
                ["message_id"] = replyTo,
                ["chat"] = new JsonObject { ["id"] = chatId, ["type"] = "private" },
                ["date"] = UnixNow
            };
        }

        EnqueueUpdate(new JsonObject { ["message"] = message });
    }

    public void EnqueueTap(long chatId, long messageId, string data, string callbackId = "cb-1")
    {
        EnqueueUpdate(new JsonObject
        {
            ["callback_query"] = new JsonObject
            {
                ["id"] = callbackId,
                ["from"] = new JsonObject { ["id"] = chatId, ["is_bot"] = false, ["first_name"] = "Owner" },
                ["message"] = new JsonObject
                {
                    ["message_id"] = messageId,
                    ["chat"] = new JsonObject { ["id"] = chatId, ["type"] = "private" },
                    ["date"] = UnixNow
                },
                ["data"] = data
            }
        });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;
        Assert.StartsWith($"/bot{Token}/", path, StringComparison.Ordinal);

        string method = path[(path.LastIndexOf('/') + 1)..];
        string json = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
        JsonObject body = JsonNode.Parse(json)!.AsObject();
        Calls.Enqueue((method, body));

        if (_faults.TryPeek(out var fault) && fault.Method == method && _faults.TryDequeue(out _))
        {
            throw fault.Exception;
        }

        if (_overrides.TryPeek(out var pendingOverride) && pendingOverride.Method == method && _overrides.TryDequeue(out var o))
        {
            return Json(o.Respond(body)!);
        }

        return method switch
        {
            "getMe" => Ok(new JsonObject { ["id"] = 1, ["is_bot"] = true, ["first_name"] = "Relay", ["username"] = "relay_bot" }),
            "sendMessage" or "editMessageText" => Ok(EchoMessage(method, body)),
            "answerCallbackQuery" => Ok(JsonValue.Create(true)),
            "getUpdates" => Ok(await TrackedNextUpdatesAsync(body, cancellationToken)),
            _ => Json("""{"ok":false,"error_code":404,"description":"Not Found"}""")
        };
    }

    private JsonObject EchoMessage(string method, JsonObject body)
    {
        long messageId = method == "sendMessage"
            ? Interlocked.Increment(ref _nextMessageId)
            : body["message_id"]!.GetValue<long>();

        var message = new JsonObject
        {
            ["message_id"] = messageId,
            ["chat"] = new JsonObject { ["id"] = body["chat_id"]!.GetValue<long>(), ["type"] = "private" },
            ["date"] = UnixNow,
            ["text"] = body["text"]!.GetValue<string>()
        };

        if (method == "sendMessage")
        {
            // Let the test react once the "server" has the message, as Telegram would.
            ThreadPool.QueueUserWorkItem(_ => MessageSent?.Invoke(messageId));
        }

        return message;
    }

    private async Task<JsonArray> TrackedNextUpdatesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        int active = Interlocked.Increment(ref _activeGetUpdates);
        int seen;

        while ((seen = Volatile.Read(ref _maxConcurrentGetUpdates)) < active)
        {
            Interlocked.CompareExchange(ref _maxConcurrentGetUpdates, active, seen);
        }

        try
        {
            return await NextUpdatesAsync(body, cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _activeGetUpdates);
        }
    }

    private async Task<JsonArray> NextUpdatesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        long offset = body["offset"]?.GetValue<long>() ?? 0;

        // Confirm (drop) everything below the offset, as Telegram does.
        while (_updates.TryPeek(out JsonObject? head) && head["update_id"]!.GetValue<long>() < offset)
        {
            _updates.TryDequeue(out _);
        }

        int timeoutSeconds = body["timeout"]?.GetValue<int>() ?? 0;
        DateTime giveUpAt = DateTime.UtcNow.AddMilliseconds(Math.Min(timeoutSeconds * 1000, 200));

        while (_updates.IsEmpty && DateTime.UtcNow < giveUpAt)
        {
            await Task.Delay(5, cancellationToken);
        }

        int limit = body["limit"]?.GetValue<int>() ?? 100;
        return new JsonArray(_updates.Take(limit).Select(u => (JsonNode)u.DeepClone()).ToArray());
    }

    private void EnqueueUpdate(JsonObject update)
    {
        update["update_id"] = Interlocked.Increment(ref _nextUpdateId);
        _updates.Enqueue(update);
    }

    private static HttpResponseMessage Ok(JsonNode result)
    {
        return Json(new JsonObject { ["ok"] = true, ["result"] = result }.ToJsonString());
    }

    private static HttpResponseMessage Json(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        int status = document.RootElement.TryGetProperty("error_code", out JsonElement code) ? code.GetInt32() : 200;

        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }
}
