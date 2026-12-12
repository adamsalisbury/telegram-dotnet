using AdamSalisbury.TelegramRelay.BotApi;
using Microsoft.Extensions.Time.Testing;

namespace AdamSalisbury.TelegramRelay.Tests;

public sealed class TelegramBotClientTests
{
    [Fact]
    public async Task SendMessage_serialises_snake_case_and_omits_nulls()
    {
        using var telegram = new FakeTelegram();
        using var client = new TelegramBotClient(FakeTelegram.Token, new HttpClient(telegram), null);

        var request = new SendMessageRequest
        {
            ChatId = 7,
            Text = "hello",
            ReplyMarkup = new InlineKeyboardMarkup { InlineKeyboard = [[new InlineKeyboardButton { Text = "Open", Url = new Uri("https://example.com/") }]] }
        };

        Message sent = await client.SendMessageAsync(request);

        var body = Assert.Single(telegram.CallsTo("sendMessage"));
        Assert.Equal(7, body["chat_id"]!.GetValue<long>());
        Assert.Equal("hello", body["text"]!.GetValue<string>());
        Assert.False(body.ContainsKey("disable_notification"));
        Assert.Equal("https://example.com/", body["reply_markup"]!["inline_keyboard"]![0]![0]!["url"]!.GetValue<string>());
        Assert.False(body["reply_markup"]!["inline_keyboard"]![0]![0]!.AsObject().ContainsKey("callback_data"));
        Assert.Equal("hello", sent.Text);
    }

    [Fact]
    public async Task Errors_become_TelegramApiException_without_the_token()
    {
        using var telegram = new FakeTelegram();
        using var client = new TelegramBotClient(FakeTelegram.Token, new HttpClient(telegram), null);
        telegram.RespondOnce("sendMessage", """{"ok":false,"error_code":403,"description":"Forbidden: bot was blocked by the user"}""");

        var ex = await Assert.ThrowsAsync<TelegramApiException>(
            () => client.SendMessageAsync(new SendMessageRequest { ChatId = 7, Text = "x" }));

        Assert.Equal(403, ex.ErrorCode);
        Assert.Equal("sendMessage", ex.Method);
        Assert.Contains("blocked", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeTelegram.Token, ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Non_api_responses_become_TelegramApiException()
    {
        using var telegram = new FakeTelegram();
        using var client = new TelegramBotClient(FakeTelegram.Token, new HttpClient(new HtmlHandler()), null);

        var ex = await Assert.ThrowsAsync<TelegramApiException>(() => client.GetMeAsync());

        Assert.Equal(502, ex.ErrorCode);
    }

    [Fact]
    public async Task Flood_control_is_retried_after_retry_after()
    {
        using var telegram = new FakeTelegram();
        var time = new FakeTimeProvider();
        using var client = new TelegramBotClient(FakeTelegram.Token, new HttpClient(telegram), time);
        telegram.RespondOnce("sendMessage", """{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 5","parameters":{"retry_after":5}}""");

        Task<Message> sending = client.SendMessageAsync(new SendMessageRequest { ChatId = 7, Text = "x" });

        await WaitUntilAsync(() => telegram.CallsTo("sendMessage").Count() == 1);
        Assert.False(sending.IsCompleted);

        time.Advance(TimeSpan.FromSeconds(5));
        Message sent = await sending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(2, telegram.CallsTo("sendMessage").Count());
        Assert.Equal("x", sent.Text);
    }

    [Fact]
    public async Task Long_flood_control_waits_are_thrown_not_retried()
    {
        using var telegram = new FakeTelegram();
        using var client = new TelegramBotClient(FakeTelegram.Token, new HttpClient(telegram), null);
        telegram.RespondOnce("sendMessage", """{"ok":false,"error_code":429,"description":"Too Many Requests","parameters":{"retry_after":3600}}""");

        var ex = await Assert.ThrowsAsync<TelegramApiException>(
            () => client.SendMessageAsync(new SendMessageRequest { ChatId = 7, Text = "x" }));

        Assert.Equal(TimeSpan.FromHours(1), ex.RetryAfter);
        Assert.Single(telegram.CallsTo("sendMessage"));
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime giveUpAt = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < giveUpAt, "Timed out waiting for a condition.");
            await Task.Delay(5);
        }
    }

    private sealed class HtmlHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway)
            {
                Content = new StringContent("<html>Bad Gateway</html>", System.Text.Encoding.UTF8, "text/html")
            });
        }
    }
}
