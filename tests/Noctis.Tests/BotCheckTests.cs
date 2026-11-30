using FreeMusicFinder;
using TL;
using Xunit;

namespace Noctis.Tests;

/// <summary>Owner #313: the Load bot's "are you a robot?" is shown inside Noctis with a Confirm button the owner taps.
/// The app never presses it by itself.</summary>
public class BotCheckTests
{
    private static Message Asks(string text, params KeyboardInlineButton[] buttons) => new()
    {
        id = 41, message = text,
        reply_markup = buttons.Length == 0 ? null : new ReplyInlineMarkup { rows = [new KeyboardInlineButtonRow { buttons = buttons }] },
    };

    private static KeyboardInlineButton Callback(string text) => new() { text = text, type = new InlineButtonTypeCallback { data = [7, 8] } };

    [Theory]
    [InlineData("Verify you're not a robot")] // DeezLoad's own words (seen 2026-12-01 02:40), one ✅ button
    [InlineData("Are you a robot?")]
    [InlineData("Please confirm you are human")]
    [InlineData("آیا شما ربات هستید؟")]
    public void ARobotQuestionWithOneButton_IsACheck(string text)
    {
        var check = BotCheck.Read("DeezLoad", "deezload2bot", Asks(text, Callback("✅")));

        Assert.NotNull(check);
        Assert.Equal(41, check.MessageId);
        Assert.Equal(text, check.Question);
        Assert.Equal(new byte[] { 7, 8 }, check.Data);
    }

    [Fact]
    public void AReplyKeyboardButton_IsACheckSentAsText()
    {
        var check = BotCheck.Read("DeezLoad", "deezload2bot", new Message
        {
            id = 3, message = "Are you a robot?",
            reply_markup = new ReplyKeyboardMarkup { rows = [new KeyboardButtonRow { buttons = [new KeyboardButton { text = "✅" }] }] },
        });

        Assert.NotNull(check);
        Assert.Null(check.Data);
        Assert.Equal("✅", check.Button);
    }

    [Fact]
    public void OtherBotMessages_AreNotChecks()
    {
        Assert.Null(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Choose a quality", Callback("FLAC"))));
        Assert.Null(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Are you a robot?")));                                    // no button
        Assert.Null(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Robot Rock - Daft Punk", Callback("1"), Callback("2")))); // a menu
        Assert.Null(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Join our channel, then check ✅", Callback("✅"))));
        // A page to open in the browser is not something Noctis can confirm.
        Assert.Null(BotCheck.Read("DeezLoad", "deezload2bot",
            Asks("Are you a robot?", new KeyboardInlineButton { text = "✅", type = new InlineButtonTypeUrl { url = "https://example.com" } })));
    }

    [Fact]
    public async Task NothingIsPressed_UntilConfirmIsTapped_AndThenOnce()
    {
        var pressed = new List<int>();
        var done = new TaskCompletionSource();
        using var notice = new BotCheckNotice((check, ct) => { pressed.Add(check.MessageId); return done.Task; }, action => action());

        var rest = BotCheck.Ask(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Are you a robot?", Callback("✅")))!);

        Assert.True(notice.IsShown);
        Assert.Equal("Are you a robot?", notice.Question);
        Assert.Equal("DeezLoad", notice.Title);
        Assert.Empty(pressed);
        Assert.Contains("Confirm", rest.Message);

        notice.Confirm.Execute(null);
        notice.Confirm.Execute(null);   // a second tap while it is being sent does nothing
        Assert.Equal([41], pressed);

        done.SetResult();
        await notice.Pending;
        Assert.False(notice.IsShown);
    }

    [Fact]
    public async Task AFailedPress_StaysWithARetry_AndCanBeDismissed()
    {
        using var notice = new BotCheckNotice((check, ct) => Task.FromException(new IOException("offline")), action => action());
        BotCheck.Ask(BotCheck.Read("DeezLoad", "deezload2bot", Asks("Are you a robot?", Callback("✅")))!);

        notice.Confirm.Execute(null);
        await notice.Pending;

        Assert.True(notice.IsShown);
        Assert.True(notice.Failed);
        notice.Dismiss.Execute(null);
        Assert.False(notice.IsShown);
    }
}
