#if DEBUG
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Interfaces;
using Wino.Mail.Controls.Core.VoiceBubble;
using Wino.Mail.Controls.Linux.VoiceBubble;
using Wino.Mail.Linux.Infrastructure.Voice;
using Wino.Mail.ViewModels.Voice;

namespace Wino.Mail.Linux.Infrastructure.Diagnostics;

internal static partial class ReaderDebugActions
{
    static partial void RegisterVoice(Adw.Application application, Func<IServiceProvider?> services) => VoiceDebugActions.Register(application, services);
}

/// <summary>
/// <c>debug-voice</c> <c>as</c> drives the running Wino Assistant:
/// <list type="bullet">
/// <item><c>status</c>: window, shortcuts, triggers, what gates them (provider state, feature, switch, dictation, the
/// assistant actions) and the bubble's content.</item>
/// <item><c>open voice|text</c> (the settings page's path; without dictation both open the box for typing),
/// <c>hotkey-fire &lt;id&gt;</c> (a portal activation of <c>assistant-voice</c> or <c>assistant-text</c>, dropped while its
/// switch is off), <c>app-key voice|text</c> (the in-app accelerator).</item>
/// <item>A typed request step by step: <c>fill &lt;text&gt;</c> opens the box with the text, as the command palette does,
/// without sending it; <c>send</c> sends what the box holds, as Enter does (one request to the provider);
/// <c>type &lt;text&gt;</c> does both; <c>plan</c> writes what the bubble shows (state, working text, the steps of the plan
/// with their details, the message, the question); <c>confirm</c> is the plan's Yes; <c>cancel</c>, <c>dismiss</c> and
/// <c>press &lt;label&gt;</c> click a visible, enabled button of the bubble by its label or tooltip (Cancel, No, Try again,
/// Dismiss), so they fail when the button is not on screen.</item>
/// </list>
/// The result goes to a last argument ending in .txt; it holds the request and the plan, so the log line
/// <c>Debug action debug-voice &lt;verb&gt;: done|failed (n chars)</c> does not.
/// </summary>
internal static class VoiceDebugActions
{
    public static void Register(Adw.Application application, Func<IServiceProvider?> services)
    {
        var action = Gio.SimpleAction.New("debug-voice", GLib.VariantType.New("as"));
        action.OnActivate += (_, args) => Run(services, args.Parameter?.GetStrv(out var _) ?? []);
        application.AddAction(action);
    }

    private static void Run(Func<IServiceProvider?> services, string[] arguments)
    {
        var verb = arguments.Length > 0 ? arguments[0] : string.Empty;
        string? path = arguments.Length > 1 && arguments[^1].EndsWith(".txt", StringComparison.Ordinal) ? arguments[^1] : null;
        var rest = arguments.Length > 1 ? arguments[1..(path is null ? arguments.Length : arguments.Length - 1)] : [];
        string result;
        try
        {
            var provider = services() ?? throw new InvalidOperationException("no services");
            var coordinator = provider.GetRequiredService<LinuxVoiceCoordinator>();
            var access = provider.GetRequiredService<LinuxVoiceHotKeyAccess>();
            switch (verb)
            {
                case "status":
                    result = Status(provider, coordinator, access);
                    break;
                case "open":
                    access.Open(Mode(rest));
                    result = Status(provider, coordinator, access);
                    break;
                case "hotkey-fire":
                    (coordinator.Host ?? throw new InvalidOperationException("Wino Assistant is not running.")).ShortcutActivated(rest.Length > 0 ? rest[0] : string.Empty);
                    result = Status(provider, coordinator, access);
                    break;
                case "app-key":
                    coordinator.PressShortcut(Mode(rest));
                    result = Status(provider, coordinator, access);
                    break;
                case "fill":
                {
                    var text = Text(rest);
                    Controller(coordinator).OpenWithText(text);
                    result = Bubble(coordinator);
                    break;
                }
                case "send":
                {
                    var bubble = View(coordinator);
                    if (bubble.State != VoiceBubbleState.Composing) throw new InvalidOperationException($"The bubble is not waiting for a request ({bubble.State}).");
                    Controller(coordinator).DebugSendTyped(bubble.ComposedText, null);
                    result = Bubble(coordinator);
                    break;
                }
                case "type":
                {
                    var text = Text(rest);
                    Controller(coordinator).DebugSendTyped(text, null);
                    result = Bubble(coordinator);
                    break;
                }
                case "plan":
                    result = Bubble(coordinator);
                    break;
                case "confirm":
                    Controller(coordinator).DebugConfirm();
                    result = "confirmed " + Bubble(coordinator);
                    break;
                case "cancel":
                    result = Press(coordinator, Label(View(coordinator).CancelText, Translator.Buttons_Cancel));
                    break;
                case "dismiss":
                    result = Press(coordinator, Label(View(coordinator).DismissText, Translator.Buttons_Dismiss));
                    break;
                case "press":
                    result = Press(coordinator, Text(rest));
                    break;
                default:
                    result = "verbs: status, open voice|text, hotkey-fire assistant-voice|assistant-text, app-key voice|text, fill <text>, send, type <text>, plan, confirm, cancel, dismiss, press <label>";
                    break;
            }
        }
        catch (Exception exception)
        {
            result = "error: " + exception.Message;
            Serilog.Log.Error(exception, "Debug action debug-voice {Verb} failed.", verb);
        }
        // The result can hold the request and the plan: it goes to the file only, the log gets its size.
        Serilog.Log.Information("Debug action debug-voice {Verb}: {Outcome} ({Chars} chars).", verb, result.StartsWith("error: ", StringComparison.Ordinal) ? "failed" : "done", result.Length);
        if (path is not null) DebugActions.WriteText(path, result);
    }

    private static VoiceBubbleInputMode Mode(string[] rest)
        => rest.Length > 0 && rest[0] == "text" ? VoiceBubbleInputMode.Text : VoiceBubbleInputMode.Voice;

    private static string Text(string[] rest)
    {
        var text = string.Join(' ', rest);
        return string.IsNullOrWhiteSpace(text) ? throw new ArgumentException("Text is required.") : text;
    }

    private static string Label(string declared, string fallback) => string.IsNullOrWhiteSpace(declared) ? fallback : declared;

    private static VoiceBubbleController Controller(LinuxVoiceCoordinator coordinator)
        => coordinator.Controller ?? throw new InvalidOperationException("Wino Assistant is not running.");

    private static IVoiceBubbleView View(LinuxVoiceCoordinator coordinator)
        => (coordinator.Host ?? throw new InvalidOperationException("Wino Assistant is not running.")).Bubble;

    private static string Status(IServiceProvider provider, LinuxVoiceCoordinator coordinator, LinuxVoiceHotKeyAccess access)
    {
        var preferences = provider.GetRequiredService<IPreferencesService>();
        var assistant = provider.GetRequiredService<IIntelligenceAccessService>().IsAvailable(IntelligenceFeatures.Assistant);
        var state = provider.GetRequiredService<IAssistantProviderService>().State;
        var application = Gio.Application.GetDefault();
        var host = coordinator.Host?.Describe() ?? "no voice host";
        return $"{host} running={access.IsActive} provider={state.Status} assistant={assistant} enabled={preferences.IsVoiceControlEnabled} " +
               $"dictation={AssistantDictation.IsAvailable} voiceSwitch={preferences.IsVoiceHotKeyEnabled} textSwitch={preferences.IsVoiceTextHotKeyEnabled} " +
               $"voiceAction={ActionState(application, AppActions.AssistantVoice)} textAction={ActionState(application, AppActions.AssistantText)} " +
               $"canConfigure={access.CanOpenSystemSettings} " + (coordinator.Host is null ? string.Empty : Bubble(coordinator));
    }

    private static string ActionState(Gio.Application? application, string name)
        => application?.LookupAction(name) is Gio.SimpleAction action ? (action.GetEnabled() ? "enabled" : "disabled") : "absent";

    /// <summary>What the bubble shows now, through the view contract the controller writes.</summary>
    private static string Bubble(LinuxVoiceCoordinator coordinator)
    {
        var bubble = View(coordinator);
        var text = new StringBuilder();
        text.Append($"state={bubble.State} mode={bubble.InputMode} canSwitchToVoice={bubble.CanSwitchToVoice} canRetry={bubble.CanRetry} ")
            .Append($"composed='{bubble.ComposedText}' transcript='{bubble.Transcript}' working='{bubble.WorkingText}' ")
            .Append($"cancelText='{bubble.CancelText}' sendText='{bubble.SendText}' dismissText='{bubble.DismissText}' ")
            .Append($"confirmText='{bubble.ConfirmText}' declineText='{bubble.DeclineText}' message='{bubble.Message?.PlainText}' ")
            .Append($"confirmation='{bubble.ConfirmationText?.PlainText}' question='{bubble.QuestionText}' caption='{bubble.QuestionCaption}'");
        if (bubble.ConfirmationGroups is { Count: > 0 } groups)
        {
            foreach (var group in groups)
            {
                text.Append($" group[{group.Kind}|'{group.Title}'|'{group.Subtitle}'|selected={group.IsSelected}]");
                foreach (var notice in group.Notices) text.Append($" notice='{notice}'");
                foreach (var step in group.Steps) text.Append($" step[{step.Number}|'{step.Text.PlainText}'|'{step.Detail}']");
            }
        }
        else if (bubble.ConfirmationSteps is { Count: > 0 } steps)
        {
            foreach (var step in steps) text.Append($" step[{step.Number}|'{step.Text.PlainText}'|'{step.Detail}']");
        }
        if (bubble is WinoVoiceBubble view)
        {
            text.Append($" view[{view.Describe()}] buttons=[{string.Join("; ", Buttons(view.Root).Select(static b => Name(b)))}]");
        }
        return text.ToString();
    }

    /// <summary>Clicks the bubble's visible, enabled button named <paramref name="label"/>, as a pointer would.</summary>
    private static string Press(LinuxVoiceCoordinator coordinator, string label)
    {
        if (View(coordinator) is not WinoVoiceBubble view) throw new InvalidOperationException("The bubble is not the GTK bubble.");
        var button = Buttons(view.Root).FirstOrDefault(button => string.Equals(Name(button), label, StringComparison.Ordinal)
            || string.Equals(button.GetTooltipText(), label, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No visible button '{label}' in the bubble; buttons: {string.Join("; ", Buttons(view.Root).Select(static b => Name(b)))}.");
        button.Activate();
        return $"pressed '{label}' " + Bubble(coordinator);
    }

    /// <summary>The mapped, sensitive buttons of the bubble: what a pointer can click now.</summary>
    private static List<Gtk.Button> Buttons(Gtk.Widget root)
    {
        var buttons = new List<Gtk.Button>();
        Collect(root, buttons);
        return buttons;

        static void Collect(Gtk.Widget widget, List<Gtk.Button> buttons)
        {
            if (!widget.GetVisible()) return;
            if (widget is Gtk.Button button && button.GetMapped() && button.IsSensitive()) buttons.Add(button);
            for (var child = widget.GetFirstChild(); child is not null; child = child.GetNextSibling()) Collect(child, buttons);
        }
    }

    /// <summary>The button's label, else the text of its labels, else its tooltip.</summary>
    private static string Name(Gtk.Button button)
    {
        if (button.GetLabel() is { Length: > 0 } label) return label.Replace("_", string.Empty, StringComparison.Ordinal);
        var parts = new List<string>();
        Texts(button, parts);
        return parts.Count > 0 ? string.Join(' ', parts) : button.GetTooltipText() ?? string.Empty;

        static void Texts(Gtk.Widget widget, List<string> parts)
        {
            for (var child = widget.GetFirstChild(); child is not null; child = child.GetNextSibling())
            {
                if (!child.GetVisible()) continue;
                if (child is Gtk.Label { } text && text.GetText() is { Length: > 0 } value) parts.Add(value);
                else Texts(child, parts);
            }
        }
    }
}
#endif
