using FreeMusicFinder;
using Noctis.Mobile.Services.Finder;
using Xunit;

namespace Noctis.Tests;

/// <summary>Owner #314: on the phone a bot that answers "join our channel first" gets its channel joined by the app;
/// the user never has to open Telegram.</summary>
public class PhoneBotJoinTests
{
    // The gate is a process-wide event: each test uses bot names of its own.
    private static void Gate(string bot) => BotJoin.Gate("Provider " + bot, bot, ["channel_of_" + bot]);

    [Fact]
    public async Task AGate_JoinsItsChannel_OncePerBotEveryTenMinutes()
    {
        var now = DateTimeOffset.UtcNow;
        var joins = new List<(string Bot, string Link)>();
        var notices = new List<string>();
        using var join = new PhoneBotJoin((bot, provider, links, ct) =>
        {
            if (bot.StartsWith("once_")) lock (joins) joins.Add((bot, links[0]));
            return Task.FromResult(true);
        }, _ => { }, notices.Add, () => now);

        Gate("once_bot");
        Gate("once_bot");
        await join.Pending;
        Assert.Equal([("once_bot", "channel_of_once_bot")], joins);

        now = now.AddMinutes(11);
        Gate("once_bot");
        await join.Pending;
        Assert.Equal(2, joins.Count);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task AChannelThatCannotBeJoined_IsSaidOnce()
    {
        var now = DateTimeOffset.UtcNow;
        var notices = new List<string>();
        using var join = new PhoneBotJoin((bot, provider, links, ct) => bot.StartsWith("fail_")
            ? Task.FromException<bool>(new IOException("offline"))
            : Task.FromResult(true), _ => { }, text => { if (text.Contains("fail_bot")) notices.Add(text); }, () => now);

        Gate("fail_bot");
        await join.Pending;
        now = now.AddMinutes(11);
        Gate("fail_bot");
        await join.Pending;

        Assert.Single(notices);
        Assert.Contains("join its channel", notices[0]);
    }

    [Fact]
    public async Task AfterDispose_NothingIsJoined()
    {
        var joined = 0;
        var join = new PhoneBotJoin((bot, provider, links, ct) =>
        {
            if (bot == "gone_bot") joined++;
            return Task.FromResult(true);
        }, _ => { }, _ => { });
        join.Dispose();

        Gate("gone_bot");
        await join.Pending;

        Assert.Equal(0, joined);
    }
}
