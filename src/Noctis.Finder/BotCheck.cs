using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows.Input;
using TL;

namespace FreeMusicFinder;

/// <summary>A bot's "are you a robot?" and its one button (owner #313). <paramref name="Data"/> is null for a button
/// under the keyboard, which is pressed by sending its text.</summary>
internal sealed record BotCheckRequest(string Provider, string Bot, int MessageId, string Question, string Button, byte[]? Data);

/// <summary>
/// Owner #313: reading that question. Nothing here, or anywhere in the app, presses the button by itself: the check is
/// there to stop that. It is shown to the user with a Confirm button (<see cref="BotCheckNotice"/>).
/// </summary>
internal static partial class BotCheck
{
    internal const string Marker = " asks if you are a robot";

    [GeneratedRegex(@"\brobot\b|\bhuman\b|captcha|ربات|روبوت|робот|человек|\brobô\b", RegexOptions.IgnoreCase)]
    private static partial Regex Words();
    [GeneratedRegex(@"\b(join|channel|subscribe)\b|канал|کانال|قناة", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelWords();

    /// <summary>The check <paramref name="message"/> asks for; null when it is not one. It has exactly one button, one
    /// Noctis can press (not a page to open).</summary>
    internal static BotCheckRequest? Read(string provider, string bot, Message message)
    {
        if (message.flags.HasFlag(Message.Flags.out_) || message.media is MessageMediaDocument) return null;
        var text = (message.message ?? "").Trim();
        string button;
        byte[]? data = null;
        if (message.reply_markup is ReplyInlineMarkup inline)
        {
            var all = inline.rows.SelectMany(r => r.buttons).ToList();
            if (all.Count != 1 || all[0].type is not InlineButtonTypeCallback callback) return null;
            (button, data) = (all[0].text, callback.data);
        }
        else if (message.reply_markup is ReplyKeyboardMarkup keyboard)
        {
            var all = keyboard.rows.SelectMany(r => r.buttons).ToList();
            if (all.Count != 1) return null;
            button = all[0].text;
        }
        else return null;
        if (ChannelWords().IsMatch(text) || !Words().IsMatch(text) && !Words().IsMatch(button)) return null;
        return new(provider, bot, message.id, text, button, data);
    }

    /// <summary>The check waiting for the user; null when there is none.</summary>
    internal static BotCheckRequest? Waiting { get; private set; }
    internal static event Action? Changed;

    /// <summary>Puts <paramref name="check"/> on the card. The request that met it goes on waiting for its song.</summary>
    internal static void Show(BotCheckRequest check)
    {
        (Waiting, Dismissed) = (check, null);
        try { Changed?.Invoke(); } catch { /* the notice is best effort; the download carries on */ }
    }

    /// <summary>The check the user closed without confirming.</summary>
    internal static BotCheckRequest? Dismissed { get; private set; }

    internal static void Dismiss(BotCheckRequest check)
    {
        Dismissed = check;
        Done(check);
    }

    /// <summary>What a settings check throws on such a question (it has no song to wait for).</summary>
    internal static SourceLimitException Ask(BotCheckRequest check)
    {
        Show(check);
        return new SourceLimitException(check.Provider, check.Provider + Marker + "; tap Confirm in Noctis.",
            DateTimeOffset.UtcNow.AddMinutes(2));
    }

    internal static void Done(BotCheckRequest check)
    {
        if (!ReferenceEquals(Waiting, check)) return;
        Waiting = null;
        Changed?.Invoke();
    }
}

/// <summary>The card the computer and the phone show for a waiting check: the bot's own words, Confirm and Close.
/// <see cref="Confirm"/> is the only thing that presses the bot's button.</summary>
public sealed class BotCheckNotice : INotifyPropertyChanged, IDisposable
{
    private readonly Func<BotCheckRequest, CancellationToken, Task> _press;
    private readonly Action<Action> _onUi;
    private bool _busy;

    internal BotCheckNotice(Func<BotCheckRequest, CancellationToken, Task> press, Action<Action> onUi)
    {
        (_press, _onUi) = (press, onUi);
        Confirm = new Tap(() => Pending = PressAsync());
        Dismiss = new Tap(() => { if (BotCheck.Waiting is { } check) BotCheck.Dismiss(check); });
        BotCheck.Changed += OnChanged;
    }

    public bool IsShown => BotCheck.Waiting is not null;
    public string Title => BotCheck.Waiting?.Provider ?? "";
    public string Question => BotCheck.Waiting?.Question is { } q ? q.Length <= 160 ? q : q[..159] + "…" : "";
    public bool IsBusy => _busy;
    /// <summary>The press did not reach the bot: Confirm tries again.</summary>
    public bool Failed { get; private set; }
    public ICommand Confirm { get; }
    public ICommand Dismiss { get; }
    /// <summary>The press under way (tests await it).</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;
    public event PropertyChangedEventHandler? PropertyChanged;

    private async Task PressAsync()
    {
        if (_busy || BotCheck.Waiting is not { } check) return;
        (_busy, Failed) = (true, false);
        Raise();
        try
        {
            await _press(check, CancellationToken.None);
            BotCheck.Done(check);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Noctis.Services.DebugLog.Write("Finder", "robot check not confirmed: " + ex.GetType().Name);
            Failed = true;
        }
        finally { _busy = false; Raise(); }
    }

    private void OnChanged() => _onUi(() => { Failed = false; Raise(); });
    private void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public void Dispose() => BotCheck.Changed -= OnChanged;

    private sealed class Tap(Action run) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => run();
    }
}
