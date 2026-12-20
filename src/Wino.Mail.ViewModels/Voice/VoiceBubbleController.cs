#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Wino.Core.Domain;
using Wino.Core.Domain.Entities.Shared;
using Wino.Core.Domain.Enums;
using Wino.Core.Domain.Exceptions;
using Wino.Core.Domain.Interfaces;
using Wino.Core.Domain.Models;
using Wino.Core.Domain.Models.Ai;
using Wino.Agent.Runtime.Brain;
using Wino.Agent.Runtime.Clarify;
using Wino.Agent.Runtime.Plan;
using Wino.Agent.Runtime.Session;
using Wino.Core.Domain.Entities.Mail;
using Wino.Core.Domain.Models.Intelligence;
using Wino.Core.Domain.Models.Voice;
using Wino.Core.Services.Assistant;
using Wino.Mail.Api.Contracts.Assistant;
using Wino.Services.Assistant;
using Wino.Mail.Controls.Core.AccountIcon;
using Wino.Mail.Controls.Core.VoiceBubble;
using Wino.Mail.ViewModels.Data;
using Wino.Core.Domain.Messaging.Client.Shell;
using Wino.Core.Domain.Messaging.UI;

namespace Wino.Mail.ViewModels.Voice;

/// <summary>
/// The assistant bubble flow on every platform: opens the bubble from the shortcut, the command palette or Settings,
/// takes the typed request and hands it to the Wino Agent Runtime when the user sends it: the provider chosen for the
/// assistant reads the words once, the runtime resolves them on the device, asks its questions here, and returns a plan.
/// A plan that only shows something runs at once; any other plan is shown, in device words, and runs only after Yes,
/// through <see cref="AgentPlanExecutor"/>. A failure is shown with its reason and nothing is sent again until the user
/// presses Try again. The platform supplies the window and shortcut through <see cref="IVoiceBubbleHost"/> and the steps
/// that open app windows through <see cref="IAgentPlanHost"/>. Everything runs on the host's UI thread. Dictation
/// surfaces follow <see cref="AssistantDictation.IsAvailable"/>.
/// </summary>
public sealed partial class VoiceBubbleController : IDisposable
{
    private static readonly TimeSpan QuestionFilterDelay = TimeSpan.FromMilliseconds(150);

    private readonly IVoiceBubbleHost _host;
    private readonly IPreferencesService _preferences;
    private readonly IIntelligenceAccessService _intelligenceAccess;
    private readonly IAssistantProviderService _assistantProvider;
    private readonly IAgentRuntimeHost _runtime;
    private readonly AgentPlanExecutor _executor;
    private readonly IPictureStorageService _pictureStorage;
    private readonly IAccountService _accountService;
    private readonly ICalendarService _calendarService;
    private readonly IAppLockService? _appLock;
    private const string DoneChoiceKey = "done";
    private const string NewAddressPrefix = "new:";
    private readonly int _defaultSuccessDismissMilliseconds;

    // The runtime session lives as long as the controller: follow-ups ("archive them too") refer to earlier turns.
    private IAgentSession? _agentSession;

    // The question on screen, its options and the people picked so far for a many-person question.
    private Clarification? _clarification;
    private readonly List<ClarificationOption> _picked = [];
    private CancellationTokenSource? _candidateCancellation;
    private string? _questionFilter;

    // The plan on screen: its steps grouped by account, and the second confirmation for steps that can't be undone.
    private ResolvedPlan? _plan;
    private List<List<int>>? _groupSteps;
    private VoiceBubbleStepGroup[]? _bubbleGroups;
    private List<int>? _riskAcceptedSteps;
    private AgentFollowUp? _followUp;
    private string _requestText = string.Empty;
    private TaskCompletionSource<bool>? _proposalAnswer;

    // What the plan just did: a "Remember this?" that follows keeps it on screen above the question.
    private string? _planResult;

    private bool _hasAccess;
    private CancellationTokenSource? _requestCancellation;

    // The items a context-aware request was opened for. They stay on the device; the provider only gets their count.
    private VoiceLocalSelection? _selection;
    private AgentSelection? _agentSelection;

    // The text of the request being typed; it stays after a failure so Try again can use it.
    private string _composed = string.Empty;

    // What Cancel does while working: true while a confirmed plan runs (Cancel stops it and closes), false while the
    // request is read (Cancel stops it and puts the request back in the box).
    private bool _isRunningPlan;

    // Try again sends the same words at once (the provider failed) or puts them back in the box to be changed.
    private bool _retrySends;
    private bool _disposed;

    private readonly IMessenger _messenger;

    public VoiceBubbleController(IVoiceBubbleHost host, IAgentPlanHost? planHost, IServiceProvider services)
    {
        _host = host;
        _preferences = services.GetRequiredService<IPreferencesService>();
        _messenger = services.GetRequiredService<IMessenger>();
        _intelligenceAccess = services.GetRequiredService<IIntelligenceAccessService>();
        _assistantProvider = services.GetRequiredService<IAssistantProviderService>();
        _runtime = services.GetRequiredService<IAgentRuntimeHost>();
        _executor = services.GetRequiredService<AgentPlanExecutor>();
        _pictureStorage = services.GetRequiredService<IPictureStorageService>();
        _accountService = services.GetRequiredService<IAccountService>();
        _calendarService = services.GetRequiredService<ICalendarService>();
        _appLock = services.GetService<IAppLockService>();
        if (planHost is not null)
            _executor.Host = planHost;
        _hasAccess = _intelligenceAccess.IsAvailable(IntelligenceFeatures.Assistant);

        var bubble = _host.Bubble;
        bubble.ShowsTranscript = true;
        _defaultSuccessDismissMilliseconds = bubble.SuccessDismissMilliseconds;
        bubble.ListeningText = Translator.VoiceBubble_Listening;
        bubble.ConfirmText = Translator.Buttons_Yes;
        bubble.DeclineText = Translator.Buttons_No;
        bubble.RetryText = Translator.Buttons_TryAgain;
        bubble.ConfirmSelectedText = Translator.VoiceBubble_ConfirmSelected;
        bubble.NoticeTitle = Translator.VoiceBubble_CantDo;
        bubble.QuestionSearchPlaceholder = Translator.VoiceQuestion_Search;
        _runtime.Prompter.Handler = ProposeAsync;
        bubble.QuestionEmptyText = Translator.VoiceQuestion_NoMatches;
        bubble.QuestionCancelText = Translator.Buttons_Cancel;
        bubble.ComposePlaceholder = Translator.VoiceBubble_ComposePlaceholder;
        bubble.CancelText = Translator.Buttons_Cancel;
        bubble.SendText = Translator.Buttons_Send;
        bubble.DismissText = Translator.Buttons_Dismiss;
        bubble.CanSwitchToVoice = AssistantDictation.IsAvailable;
        bubble.ComposedTextChanged += BubbleComposedTextChanged;
        bubble.QuestionFilterChanged += BubbleQuestionFilterChanged;
        bubble.ChoiceSelected += BubbleChoiceSelected;
        bubble.SendRequested += BubbleSendRequested;
        bubble.CancelRequested += BubbleCancelRequested;
        bubble.ConfirmRequested += BubbleConfirmRequested;
        bubble.RetryRequested += BubbleRetryRequested;
        bubble.Dismissed += BubbleDismissed;
        bubble.ExitCompleted += BubbleExitCompleted;
        _host.HotKeyPressed += HostHotKeyPressed;

        var messenger = _messenger;
        messenger.Register<VoiceBubbleController, PreferenceChangedMessage>(this, static (controller, message) => controller._host.Post(() => controller.PreferenceChanged(message.PropertyName)));
        messenger.Register<VoiceBubbleController, IntelligenceAccessChanged>(this, static (controller, message) => controller._host.Post(() => controller.ApplyAccess(message.Available.HasFlag(IntelligenceFeatures.Assistant))));
        messenger.Register<VoiceBubbleController, VoiceSelectionRequested>(this, static (controller, message) => controller._host.Post(() => controller.OpenForSelection(message.Selection)));
        messenger.Register<VoiceBubbleController, AssistantOpenRequested>(this, static (controller, message) => controller._host.Post(() => controller.OpenWithText(message.Text)));

        ApplyHotKey();
    }

    private VoiceBubbleState State => _host.Bubble.State;

    private bool IsUsable => IsUsableWith(_hasAccess, _preferences);

    private static bool IsUsableWith(bool hasAccess, IPreferencesService preferences) => hasAccess && preferences.IsVoiceControlEnabled;

    /// <summary>
    /// Whether the assistant can be opened now: a provider is chosen for the assistant, complete and agreed to, and the
    /// assistant is switched on. The same rule decides whether the bubble opens, so callers that offer the assistant
    /// (the command palette) agree with it.
    /// </summary>
    public static bool IsAssistantUsable(IIntelligenceAccessService intelligenceAccess, IPreferencesService preferences)
        => IsUsableWith(intelligenceAccess.IsAvailable(IntelligenceFeatures.Assistant), preferences);

    /// <summary>
    /// Tries the voice shortcut before Settings saves it. While <see cref="AssistantDictation.IsAvailable"/> is false
    /// a valid shortcut is accepted and stays unregistered.
    /// </summary>
    public bool TryConfigureHotKey(bool enabled, HotKeyGesture gesture) => TryConfigureHotKey(VoiceBubbleInputMode.Voice, enabled, gesture);

    /// <summary>
    /// Tries the shortcut that opens the bubble in <paramref name="mode"/>. It is registered only while the assistant
    /// is usable (and, for the voice shortcut, while dictation exists); the two shortcuts must differ only then.
    /// </summary>
    public bool TryConfigureHotKey(VoiceBubbleInputMode mode, bool enabled, HotKeyGesture gesture)
    {
        var normalized = gesture.Normalize();
        if (_disposed || !_host.CanRegisterHotKey(normalized))
            return false;
        if (AssistantDictation.IsAvailable && normalized == OtherGesture(mode).Normalize())
            return false;

        return _host.TrySetHotKey(mode, enabled && IsUsable && IsModeAvailable(mode) ? gesture : null);
    }

    private static bool IsModeAvailable(VoiceBubbleInputMode mode) => mode == VoiceBubbleInputMode.Text || AssistantDictation.IsAvailable;

    /// <summary>Opens the bubble for typing. Without dictation, the voice mode opens it for typing too.</summary>
    public void Open(VoiceBubbleInputMode mode)
    {
        if (_disposed || !IsUsable || ShowLockedIfLocked())
            return;

        ClearSelection();
        StartComposing(string.Empty);
    }

    /// <summary>Opens the bubble for typing with <paramref name="text"/> in the box, ready to send.</summary>
    public void OpenWithText(string text)
    {
        if (_disposed || !IsUsable || ShowLockedIfLocked())
            return;

        ClearSelection();
        StartComposing(text ?? string.Empty);
    }

    /// <summary>
    /// Opens the bubble for typing about <paramref name="selection"/>: the request carries a description of the items
    /// (kind, count, flags, hashed people) and the plan's commands on the selection act on these items.
    /// </summary>
    public void OpenForSelection(VoiceLocalSelection selection)
    {
        if (_disposed || !IsUsable || selection.Count == 0 || ShowLockedIfLocked())
            return;

        StartComposing(string.Empty);
        _selection = selection;
        _agentSelection = null;
        _host.Bubble.ComposePlaceholder = SelectionPlaceholder(selection);
    }

    private static string SelectionPlaceholder(VoiceLocalSelection selection)
    {
        var count = selection.Count;
        return selection.Kind switch
        {
            AssistantSelectionKind.Mail => count == 1 ? Translator.VoiceBubble_AskAbout_Mail : string.Format(CultureInfo.CurrentCulture, Translator.VoiceBubble_AskAbout_Mails, count),
            AssistantSelectionKind.Event => count == 1 ? Translator.VoiceBubble_AskAbout_Event : string.Format(CultureInfo.CurrentCulture, Translator.VoiceBubble_AskAbout_Events, count),
            AssistantSelectionKind.Task => count == 1 ? Translator.VoiceBubble_AskAbout_Task : string.Format(CultureInfo.CurrentCulture, Translator.VoiceBubble_AskAbout_Tasks, count),
            AssistantSelectionKind.Contact => count == 1 ? Translator.VoiceBubble_AskAbout_Contact : string.Format(CultureInfo.CurrentCulture, Translator.VoiceBubble_AskAbout_Contacts, count),
            _ => Translator.VoiceBubble_AskAbout_Folder
        };
    }

    private void ClearSelection()
    {
        if (_selection is null)
            return;

        _selection = null;
        _agentSelection = null;
        _host.Bubble.ComposePlaceholder = Translator.VoiceBubble_ComposePlaceholder;
    }

    /// <summary>The selection as the runtime's ids and flags, built once per selection.</summary>
    private async Task<AgentSelection?> GetAgentSelectionAsync(CancellationToken cancellationToken)
    {
        if (_selection is not { } selection)
            return null;

        if (_agentSelection is null)
        {
            try
            {
                _agentSelection = await AgentSelectionBuilder.BuildAsync(selection, _accountService, _calendarService, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning(ex, "Could not describe the selection for the assistant.");
                return null;
            }
        }

        return _agentSelection;
    }

    private async Task<IAgentSession> GetSessionAsync(CancellationToken cancellationToken)
    {
        await _runtime.EnsureInitializedAsync(cancellationToken);
        return _agentSession ??= _runtime.Runtime.OpenSession();
    }

    private HotKeyGesture OtherGesture(VoiceBubbleInputMode mode) => mode == VoiceBubbleInputMode.Voice
        ? new HotKeyGesture(_preferences.VoiceTextHotKeyKey, _preferences.VoiceTextHotKeyModifiers)
        : new HotKeyGesture(_preferences.VoiceHotKeyKey, _preferences.VoiceHotKeyModifiers);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_runtime.Prompter.Handler == ProposeAsync)
            _runtime.Prompter.Handler = null;
        _messenger.UnregisterAll(this);
        _host.HotKeyPressed -= HostHotKeyPressed;
        var bubble = _host.Bubble;
        bubble.SendRequested -= BubbleSendRequested;
        bubble.CancelRequested -= BubbleCancelRequested;
        bubble.ConfirmRequested -= BubbleConfirmRequested;
        bubble.RetryRequested -= BubbleRetryRequested;
        bubble.Dismissed -= BubbleDismissed;
        bubble.ExitCompleted -= BubbleExitCompleted;
        bubble.QuestionFilterChanged -= BubbleQuestionFilterChanged;
        bubble.ChoiceSelected -= BubbleChoiceSelected;
        bubble.ComposedTextChanged -= BubbleComposedTextChanged;
        EndRequest();

        // The assistant went away (provider removed, agreement withdrawn): no shortcut may stay registered and no
        // bubble may stay on screen, whatever the platform does with its window next.
        if (_proposalAnswer is { } proposal)
        {
            _proposalAnswer = null;
            proposal.TrySetResult(false);
        }

        _host.TrySetHotKey(VoiceBubbleInputMode.Voice, null);
        _host.TrySetHotKey(VoiceBubbleInputMode.Text, null);
        if (State != VoiceBubbleState.Hidden)
            Present(VoiceBubbleState.Hidden);
        _host.Hide();
    }

    private void ApplyHotKey()
    {
        if (_disposed)
            return;

        RegisterHotKey(VoiceBubbleInputMode.Voice, _preferences.IsVoiceHotKeyEnabled, new HotKeyGesture(_preferences.VoiceHotKeyKey, _preferences.VoiceHotKeyModifiers));
        RegisterHotKey(VoiceBubbleInputMode.Text, _preferences.IsVoiceTextHotKeyEnabled, new HotKeyGesture(_preferences.VoiceTextHotKeyKey, _preferences.VoiceTextHotKeyModifiers));
    }

    private void RegisterHotKey(VoiceBubbleInputMode mode, bool enabled, HotKeyGesture gesture)
    {
        // The text shortcut yields when it equals a registered voice one.
        var clashes = mode == VoiceBubbleInputMode.Text && AssistantDictation.IsAvailable && _preferences.IsVoiceHotKeyEnabled
            && gesture.Normalize() == OtherGesture(mode).Normalize();
        var shouldRegister = IsUsable && enabled && IsModeAvailable(mode) && !clashes;
        if (!_host.TrySetHotKey(mode, shouldRegister ? gesture : null))
            Log.Warning("Could not register {Modifiers}+{Key} for the assistant ({Mode}). Another application may own it.", gesture.Modifiers, gesture.Key, mode);
    }

    private void ApplyAccess(bool hasAccess)
    {
        if (_disposed || _hasAccess == hasAccess)
            return;

        _hasAccess = hasAccess;
        if (!IsUsable)
            Close();

        ApplyHotKey();
    }

    private void PreferenceChanged(string propertyName)
    {
        if (_disposed)
            return;

        switch (propertyName)
        {
            case nameof(IPreferencesService.IsVoiceControlEnabled):
                if (!IsUsable)
                    Close();
                ApplyHotKey();
                break;
            case nameof(IPreferencesService.IsVoiceHotKeyEnabled):
            case nameof(IPreferencesService.VoiceHotKeyKey):
            case nameof(IPreferencesService.VoiceHotKeyModifiers):
            case nameof(IPreferencesService.IsVoiceTextHotKeyEnabled):
            case nameof(IPreferencesService.VoiceTextHotKeyKey):
            case nameof(IPreferencesService.VoiceTextHotKeyModifiers):
                ApplyHotKey();
                break;
        }
    }

    private void HostHotKeyPressed(object? sender, VoiceBubbleInputMode mode)
    {
        if (_disposed || !IsUsable)
            return;

        if (!IsModeAvailable(mode))
            return;

        switch (State)
        {
            case VoiceBubbleState.Hidden:
                Open(mode);
                break;
            case VoiceBubbleState.Composing when !string.IsNullOrWhiteSpace(_composed):
                Send();
                break;
            default:
                Close();
                break;
        }
    }

    /// <summary>Shows the bubble for typing with <paramref name="text"/> in the box. Nothing is sent until the user sends it.</summary>
    private void StartComposing(string text)
    {
        EndRequest();

        _composed = text;
        var bubble = _host.Bubble;
        bubble.InputMode = VoiceBubbleInputMode.Text;
        bubble.Transcript = null;
        bubble.InterimTranscript = null;
        bubble.WorkingText = string.Empty;
        bubble.ComposedText = text;
        bubble.CanSwitchToVoice = AssistantDictation.IsAvailable;
        bubble.CanRetry = false;
        if (State == VoiceBubbleState.Hidden)
            _host.Show(_preferences.VoiceBubblePosition);
        Present(VoiceBubbleState.Composing);
    }

#if DEBUG
    /// <summary>Debug bridge: types <paramref name="text"/> into the bubble and sends it as the user would, about
    /// <paramref name="selection"/> when given (the mail list's "ask about these").</summary>
    public void DebugSendTyped(string text, VoiceLocalSelection? selection)
    {
        if (selection is not null) OpenForSelection(selection);
        else Open(VoiceBubbleInputMode.Text);
        _composed = text;
        _host.Bubble.ComposedText = text;
        SendTyped();
    }

    /// <summary>Debug bridge: the plan's Run button.</summary>
    public void DebugConfirm() => Confirm();
#endif

    /// <summary>
    /// Sends the typed request: one request to the assistant's provider, now, because the user sent it. A transcriber on
    /// the device will hand its text in here too, as <see cref="AgentInputKind.Spoken"/>.
    /// </summary>
    private void SendTyped(AgentInputKind input = AgentInputKind.Typed)
    {
        var text = _composed.Trim();
        if (text.Length == 0)
        {
            Close();
            return;
        }

        EndRequest();
        var bubble = _host.Bubble;
        bubble.Transcript = text;
        bubble.WorkingText = WaitingText();
        Present(VoiceBubbleState.Analyzing);

        var cancellation = new CancellationTokenSource();
        _requestCancellation = cancellation;
        _ = RunTypedRequestAsync(text, input, cancellation);
    }

    private string WaitingText()
        => _assistantProvider.State.ProviderName is { Length: > 0 } name
            ? string.Format(CultureInfo.CurrentCulture, Translator.AssistantBubble_WaitingFormat, name)
            : Translator.AssistantBubble_Working;

    private async Task RunTypedRequestAsync(string text, AgentInputKind input, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var started = Stopwatch.GetTimestamp();
        try
        {
            var session = await GetSessionAsync(token);
            var selection = await GetAgentSelectionAsync(token);
            if (IsStale(cancellation))
                return;

            _requestText = text;
            var turn = await session.HandleAsync(new AgentRequest(text, input, selection, selection?.AccountId), token);

            await ShowTurnAsync(turn, cancellation);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Log.Information("Assistant request cancelled by the user after {Milliseconds} ms", (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (AssistantRequestException ex)
        {
            Log.Information("Assistant request failed: {Failure} after {Milliseconds} ms", ex.Failure, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (!IsStale(cancellation))
            {
                // A provider failure can pass by itself: Try again sends the same words. Other failures need other
                // words (or the settings), so Try again puts the request back in the box.
                Fail(AssistantFailureText.Describe(ex), canRetry: ex.Failure != AssistantFailure.NotConfigured, retrySends: ex.Failure == AssistantFailure.Provider);
            }
        }
        catch (IntelligenceNotConfiguredException)
        {
            if (!IsStale(cancellation))
                Fail(Translator.Assistant_Error_NotConfigured, canRetry: false);
        }
        catch (Exception ex)
        {
            // Only the kind of error: its message may quote the request.
            Log.Error("The typed assistant request failed: {Error}", ex.GetType().Name);
            if (!IsStale(cancellation))
                Fail(Translator.Assistant_Error_Unexpected, canRetry: true);
        }
    }

    private bool IsStale(CancellationTokenSource cancellation)
        => _disposed || cancellation.IsCancellationRequested || !ReferenceEquals(cancellation, _requestCancellation);

    /// <summary>Sends the typed request.</summary>
    private void Send()
    {
        if (ShowLockedIfLocked())
            return;

        if (State == VoiceBubbleState.Composing)
            SendTyped();
    }

    /// <summary>What the runtime returned: a question, a plan to confirm, a message, or nothing.</summary>
    private async Task ShowTurnAsync(AgentTurn turn, CancellationTokenSource cancellation)
    {
        if (IsStale(cancellation))
            return;

        switch (turn)
        {
            case AgentTurn.Clarify clarify:
                AskQuestion(clarify.Clarification);
                break;
            case AgentTurn.Plan plan:
                await ShowPlanAsync(plan.Resolved, cancellation);
                break;
            case AgentTurn.Message message:
                ShowMessage(message);
                break;
            default:
                Close();
                break;
        }
    }

    private void ShowMessage(AgentTurn.Message message)
    {
        var text = message.Kind switch
        {
            AgentMessageKind.Remembered => Translator.AssistantMessage_Remembered,
            AgentMessageKind.Forgotten => Translator.AssistantMessage_Forgotten,
            AgentMessageKind.ProposalSaved => Translator.AssistantMessage_ProposalSaved,
            AgentMessageKind.StandingRuleRefused => Translator.AssistantMessage_StandingRuleRefused,
            AgentMessageKind.OutOfScope => Translator.AssistantMessage_OutOfScope,
            AgentMessageKind.NeedsPreviousRequest => Translator.AssistantMessage_NeedsPreviousRequest,
            AgentMessageKind.NothingMatched => Translator.AssistantMessage_NothingMatched,
            AgentMessageKind.Undone => Translator.AssistantMessage_Undone,
            AgentMessageKind.Answer => Translator.AssistantMessage_Answer,
            AgentMessageKind.Unavailable => Translator.AssistantMessage_Unavailable,
            AgentMessageKind.RecipientNotFound => Translator.AssistantMessage_RecipientNotFound,
            AgentMessageKind.TooManyItems => Translator.AssistantMessage_TooManyItems,
            AgentMessageKind.TooManyDrafts => Translator.AssistantMessage_TooManyDrafts,
            AgentMessageKind.FolderTooLarge => Translator.AssistantMessage_FolderTooLarge,
            _ => Translator.VoiceBubble_Error_NotUnderstood,
        };

        // A refused standing rule can still run once now: the follow-up carries the reading without its condition.
        if (message.FollowUps.FirstOrDefault(static f => f.Kind == AgentFollowUpKind.RunOnce && f.Resubmit is not null) is { } runOnce)
        {
            _followUp = runOnce;
            var bubble = _host.Bubble;
            bubble.ConfirmationText = VoiceBubbleText.FromMarked(text);
            bubble.ConfirmationSteps = null;
            bubble.ConfirmationGroups = string.IsNullOrWhiteSpace(runOnce.Gloss)
                ? null
                : new[] { new VoiceBubbleStepGroup(VoiceBubbleStepGroupKind.None, null, null, Array.Empty<IAccountIconInfo>(), new[] { new VoiceBubbleStep(VoiceBubbleText.FromMarked(runOnce.Gloss)) }) };
            bubble.ConfirmText = Translator.AssistantPlan_RunOnce;
            bubble.DeclineText = Translator.Buttons_Cancel;
            Present(VoiceBubbleState.Confirmation);
            return;
        }

        if (message.Kind is AgentMessageKind.Remembered or AgentMessageKind.Forgotten or AgentMessageKind.ProposalSaved or AgentMessageKind.Undone)
        {
            var bubble = _host.Bubble;
            bubble.SuccessDismissMilliseconds = _defaultSuccessDismissMilliseconds;
            bubble.Message = VoiceBubbleText.FromMarked(string.IsNullOrWhiteSpace(message.Gloss) ? text : text + "\n" + message.Gloss);
            Present(VoiceBubbleState.Success);
            return;
        }

        Fail(text, canRetry: message.Kind is AgentMessageKind.NotUnderstood or AgentMessageKind.NeedsPreviousRequest or AgentMessageKind.RecipientNotFound or AgentMessageKind.TooManyItems or AgentMessageKind.TooManyDrafts);
    }

    private void AskQuestion(Clarification clarification)
    {
        EndQuestions();
        _clarification = clarification;
        var bubble = _host.Bubble;
        bubble.QuestionText = QuestionText(clarification);
        bubble.IsQuestionSearchable = clarification.Searchable || clarification.Options.Count > 8;
        bubble.QuestionCaption = clarification.Kind is ClarificationKind.PickPerson or ClarificationKind.PickPeople or ClarificationKind.PickAccount
            or ClarificationKind.PickContainer or ClarificationKind.PickSender
            ? Translator.AssistantQuestion_RememberCaption
            : null;
        bubble.ClearQuestionFilter();
        bubble.SetChoices([]);
        Present(VoiceBubbleState.Question);
        _questionFilter = clarification.Filter;
        _ = LoadChoicesAsync(null, TimeSpan.Zero);
    }

    private static string QuestionText(Clarification c)
    {
        var said = c.SaidAs?.Trim() ?? string.Empty;
        string With(string named, string unnamed) => said.Length == 0 ? unnamed : string.Format(CultureInfo.CurrentCulture, named, said);
        return c.Kind switch
        {
            ClarificationKind.PickPerson => With(Translator.AssistantQuestion_PickPerson, Translator.AssistantQuestion_PickPerson.Replace("“{0}”", "").Trim()),
            ClarificationKind.PickPeople => With(Translator.AssistantQuestion_PickPeople, Translator.AssistantQuestion_PickPeople),
            ClarificationKind.PickSender => With(Translator.AssistantQuestion_PickSender, Translator.AssistantQuestion_PickSender),
            ClarificationKind.PickAccount => With(Translator.AssistantQuestion_PickAccount, Translator.AssistantQuestion_PickAccount_Unnamed),
            ClarificationKind.PickContainer => With(Translator.AssistantQuestion_PickContainer, Translator.AssistantQuestion_PickContainer_Unnamed),
            ClarificationKind.ChooseKind => With(Translator.AssistantQuestion_ChooseKind, Translator.AssistantQuestion_ChooseKind),
            ClarificationKind.ChooseItem => With(Translator.AssistantQuestion_ChooseItem, Translator.AssistantQuestion_ChooseItem_Unnamed),
            ClarificationKind.ChooseAction => With(Translator.AssistantQuestion_ChooseAction, Translator.AssistantQuestion_ChooseAction),
            ClarificationKind.ConfirmTime => With(Translator.AssistantQuestion_ConfirmTime, Translator.AssistantQuestion_ConfirmTime),
            ClarificationKind.ConfirmForget => With(Translator.AssistantQuestion_ConfirmForget, Translator.AssistantQuestion_ConfirmForget),
            _ => said,
        };
    }

    private void BubbleQuestionFilterChanged(object? sender, string filter)
    {
        if (_clarification is null)
            return;

        _questionFilter = filter;
        _ = LoadChoicesAsync(filter, QuestionFilterDelay);
    }

    /// <summary>
    /// The question's choices, filtered on the device by what the user typed (title and detail, ignoring case and
    /// accents). A person question also offers a typed address. A newer filter replaces the one in flight.
    /// </summary>
    private async Task LoadChoicesAsync(string? filter, TimeSpan delay)
    {
        _candidateCancellation?.Cancel();
        _candidateCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _candidateCancellation = cancellation;
        var token = cancellation.Token;

        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, token);

            if (_clarification is not { } question || token.IsCancellationRequested || State != VoiceBubbleState.Question)
                return;

            var text = filter?.Trim() ?? string.Empty;
            var compare = CultureInfo.CurrentCulture.CompareInfo;
            bool Matches(string? value) => !string.IsNullOrWhiteSpace(value) && compare.IndexOf(value, text, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
            var options = question.Options
                .Where(o => text.Length == 0 || Matches(o.Title) || Matches(o.Detail) || Matches(o.Group))
                .Where(o => !question.AllowsMany || !_picked.Exists(p => p.Key == o.Key))
                .ToList();

            var accounts = await _accountService.GetAccountsAsync() ?? [];
            if (token.IsCancellationRequested)
                return;

            var choices = new List<VoiceBubbleChoice>(options.Count + 4);
            if (question.AllowsMany && _picked.Count > 0)
            {
                choices.Add(new VoiceBubbleChoice(DoneChoiceKey,
                    string.Format(CultureInfo.CurrentCulture, Translator.AssistantQuestion_Done, _picked.Count),
                    string.Join(", ", _picked.Select(static p => p.Title)), null));
            }

            if (question.AllowsNewAddress && text.Contains('@') && text.Contains('.') && !text.Contains(' '))
                choices.Add(new VoiceBubbleChoice(NewAddressPrefix + text, string.Format(CultureInfo.CurrentCulture, Translator.AssistantQuestion_UseAddress, text), null, null));

            string? group = null;
            foreach (var option in options)
            {
                var account = option.Ref.AccountId is { } id ? accounts.FirstOrDefault(a => a.Id == id) : null;
                if (!string.IsNullOrWhiteSpace(option.Group))
                {
                    if (!string.Equals(group, option.Group, StringComparison.Ordinal))
                    {
                        group = option.Group;
                        choices.Add(new VoiceBubbleChoice("h:" + option.Key, option.Group, null, account is null ? null : ToIcon(account), isHeader: true));
                    }

                    choices.Add(new VoiceBubbleChoice(option.Key, option.Title, option.Detail, null));
                    continue;
                }

                choices.Add(new VoiceBubbleChoice(option.Key, option.Title, option.Detail,
                    option.Ref.Kind == ItemKind.Account && account is not null ? ToIcon(account) : null));
            }

            if (!token.IsCancellationRequested && State == VoiceBubbleState.Question)
                _host.Bubble.SetChoices(choices);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not load the choices for an assistant question.");
        }
    }

    /// <summary>An answer goes back to the runtime, which asks its next question or returns the plan.</summary>
    private void BubbleChoiceSelected(object? sender, VoiceBubbleChoice choice)
    {
        if (_clarification is not { } question || choice.Key.StartsWith("h:", StringComparison.Ordinal))
            return;

        ClarificationAnswer answer;
        if (choice.Key.StartsWith(NewAddressPrefix, StringComparison.Ordinal))
        {
            answer = new ClarificationAnswer(question.Id, [], choice.Key[NewAddressPrefix.Length..]);
        }
        else if (question.AllowsMany && choice.Key != DoneChoiceKey)
        {
            if (question.Options.FirstOrDefault(o => o.Key == choice.Key) is { } member)
                _picked.Add(member);

            _host.Bubble.ClearQuestionFilter();
            _ = LoadChoicesAsync(null, TimeSpan.Zero);
            return;
        }
        else if (question.AllowsMany)
        {
            if (_picked.Count == 0)
                return;

            answer = new ClarificationAnswer(question.Id, _picked.Select(static p => p.Key).ToList());
        }
        else
        {
            answer = ClarificationAnswer.Pick(question.Id, choice.Key);
        }

        EndQuestions();
        if (_requestCancellation is not { } cancellation || _agentSession is not { } session)
        {
            Close();
            return;
        }

        // The answer is resolved on the device: nothing is sent to the provider.
        _host.Bubble.WorkingText = Translator.AssistantBubble_Working;
        Present(VoiceBubbleState.Analyzing);
        _ = AnswerAsync(session, answer, cancellation);
    }

    private async Task AnswerAsync(IAgentSession session, ClarificationAnswer answer, CancellationTokenSource cancellation)
    {
        try
        {
            var turn = await session.AnswerAsync(answer, cancellation.Token);
            await ShowTurnAsync(turn, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Continuing an assistant request after its question failed: {Error}", ex.GetType().Name);
            if (!IsStale(cancellation))
                Fail(Translator.Assistant_Error_Unexpected, canRetry: true);
        }
    }

    private void EndQuestions()
    {
        _candidateCancellation?.Cancel();
        _candidateCancellation?.Dispose();
        _candidateCancellation = null;
        _clarification = null;
        _questionFilter = null;
        _picked.Clear();
    }

    /// <summary>
    /// Shows the resolved plan, its steps grouped by account, each step in the device's words (what, which mails and
    /// how many, which folder or recipients). A plan whose steps only show something runs at once; a plan with any
    /// step that changes, sends or deletes waits for Yes, and steps that can't be undone get a second confirmation.
    /// </summary>
    private async Task ShowPlanAsync(ResolvedPlan plan, CancellationTokenSource cancellation)
    {
        if (plan.Steps.Count == 0)
        {
            Fail(Translator.VoiceBubble_Error_NotUnderstood, canRetry: true);
            return;
        }

        var accounts = await _accountService.GetAccountsAsync() ?? [];
        if (IsStale(cancellation))
            return;

        _plan = plan;
        _followUp = null;
        _riskAcceptedSteps = null;
        var groups = plan.Steps.GroupBy(step => AccountOf(step)).ToList();
        _groupSteps = groups.Select(static g => g.Select(static step => step.N).ToList()).ToList();
        _bubbleGroups = groups.Select((g, index) => ToBubbleGroup(g.Key is { } id ? accounts.FirstOrDefault(a => a.Id == id) : null, g.ToList(),
            index == 0 && plan.MayHaveMisunderstood ? (string[])[Translator.AssistantPlan_Misunderstood] : (string[])[])).ToArray();

        if (!plan.NeedsConfirmation && !plan.MayHaveMisunderstood)
        {
            _ = RunPlanAsync(plan.Steps.Select(static step => step.N).ToList());
            return;
        }

        var bubble = _host.Bubble;
        bubble.ConfirmText = Translator.Buttons_Yes;
        bubble.DeclineText = Translator.Buttons_No;
        bubble.ConfirmationText = null;
        bubble.ConfirmationSteps = null;
        bubble.ConfirmationGroups = _bubbleGroups;
        Present(VoiceBubbleState.Confirmation);
    }

    private static Guid? AccountOf(ResolvedStep step) => step.Target switch
    {
        StepTarget.Mails m => m.AccountId,
        StepTarget.Events e => e.AccountId,
        StepTarget.Tasks t => t.AccountId,
        StepTarget.Folder f => f.AccountId,
        StepTarget.TaskListTarget l => l.AccountId,
        StepTarget.MailItems m when m.Items.Count > 0 => m.Items[0].AccountId,
        StepTarget.EventItems e when e.Items.Count > 0 => e.Items[0].AccountId,
        StepTarget.TaskItems t when t.Items.Count > 0 => t.Items[0].AccountId,
        _ => step.Args switch
        {
            StepArgs.DraftArgs d => d.AccountId,
            StepArgs.FolderArgs f => f.AccountId,
            StepArgs.SystemArgs s => s.AccountId,
            _ => null,
        },
    };

    /// <summary>
    /// Yes or Run once: runs the accepted accounts' steps (or the refused rule once), after a second confirmation when
    /// a step can't be undone easily. Cancelling the second confirmation drops the whole plan.
    /// </summary>
    private void Confirm()
    {
        if (ShowLockedIfLocked())
            return;

        if (_followUp is { Resubmit: { } resubmit })
        {
            _followUp = null;
            if (_requestCancellation is not { } cancellation || _agentSession is not { } session)
            {
                Close();
                return;
            }

            _host.Bubble.WorkingText = Translator.AssistantBubble_Working;
            Present(VoiceBubbleState.Analyzing);
            _ = RunOnceAsync(session, resubmit, cancellation);
            return;
        }

        if (_proposalAnswer is { } proposal)
        {
            // Like "No", the answer ends the question; a further proposal shows the bubble again.
            _proposalAnswer = null;
            proposal.TrySetResult(true);
            if (State == VoiceBubbleState.Confirmation)
                Present(VoiceBubbleState.Hidden);
            return;
        }

        if (_plan is not { } plan || _groupSteps is null || _bubbleGroups is null)
        {
            Close();
            return;
        }

        if (_riskAcceptedSteps is { } confirmed)
        {
            _riskAcceptedSteps = null;
            _ = RunPlanAsync(confirmed);
            return;
        }

        var accepted = _bubbleGroups
            .Select((group, index) => (Group: group, Index: index))
            .Where(static entry => entry.Group.CanSelect && entry.Group.IsSelected)
            .SelectMany(entry => _groupSteps[entry.Index])
            .ToList();
        if (accepted.Count == 0)
        {
            Close();
            return;
        }

        var risky = plan.Steps.Where(step => accepted.Contains(step.N) && step.Risk == RiskLevel.High).ToList();
        if (risky.Count == 0)
        {
            _ = RunPlanAsync(accepted);
            return;
        }

        _riskAcceptedSteps = accepted;
        var bubble = _host.Bubble;
        var steps = risky.Select(static step => new VoiceBubbleStep(VoiceBubbleText.FromMarked(step.Gloss ?? step.Action.ToString()),
            CountLabel(step))).ToArray();
        bubble.ConfirmationText = VoiceBubbleText.FromMarked(Translator.AssistantPlan_ConfirmHighRisk);
        bubble.ConfirmationGroups = new[] { new VoiceBubbleStepGroup(VoiceBubbleStepGroupKind.None, null, null, Array.Empty<IAccountIconInfo>(), steps) };
        bubble.ConfirmText = Translator.VoiceGuard_Continue;
        bubble.DeclineText = Translator.Buttons_Cancel;
        Present(VoiceBubbleState.Confirmation);
    }

    private async Task RunOnceAsync(IAgentSession session, AssistantReading reading, CancellationTokenSource cancellation)
    {
        try
        {
            var selection = await GetAgentSelectionAsync(cancellation.Token);
            var turn = await session.HandleAsync(new AgentRequest(_requestText, AgentInputKind.Typed, selection, selection?.AccountId, reading), cancellation.Token);
            await ShowTurnAsync(turn, cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Log.Error("Running a refused rule once failed: {Error}", ex.GetType().Name);
            if (!IsStale(cancellation))
                Fail(Translator.Assistant_Error_Unexpected, canRetry: false);
        }
    }

    /// <summary>
    /// Confirms the accepted steps with the runtime, runs the plan through the executor, reports the outcome back (the
    /// conversation context and the "Remember this?" proposals use it) and shows what happened.
    /// </summary>
    private async Task RunPlanAsync(IReadOnlyList<int> accepted)
    {
        var cancellation = _requestCancellation;
        if (cancellation is null || _agentSession is not { } session || _plan is not { } plan || _executor.Host is null)
        {
            Fail(Translator.Assistant_Error_Unexpected, canRetry: false);
            return;
        }

        _isRunningPlan = true;
        _host.Bubble.WorkingText = Translator.AssistantBubble_Running;
        Present(VoiceBubbleState.Analyzing);

        PlanOutcome outcome;
        ResolvedPlan toRun;
        try
        {
            var confirmed = await session.ConfirmAsync(new PlanConfirmation(plan.Id, accepted), cancellation.Token);
            if (confirmed is not AgentTurn.Plan { Resolved: { } ready })
            {
                Close();
                return;
            }

            toRun = ready;
            outcome = await _executor.ExecuteAsync(toRun, new Progress<StepOutcome>(), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Log.Error("Running an assistant plan failed: {Error}", ex.GetType().Name);
            if (!IsStale(cancellation))
                Fail(Translator.Assistant_Error_PlanFailed, canRetry: false);
            return;
        }
        finally
        {
            _isRunningPlan = false;
        }

        if (IsStale(cancellation))
            return;

        _plan = null;
        var lines = new List<string>();
        var failed = false;
        foreach (var step in outcome.Steps)
        {
            var gloss = toRun.Steps.FirstOrDefault(s => s.N == step.N)?.Gloss ?? string.Empty;
            switch (step.Status)
            {
                case StepStatus.Done:
                    // What the device did ("3 mails archived"), or what was planned when the step says nothing more.
                    if (step.Detail is { Length: > 0 } done) lines.Add(SentenceStart(done));
                    else if (gloss.Length > 0) lines.Add(gloss);
                    break;
                case StepStatus.NothingMatched:
                    lines.Add(gloss.Length > 0 ? gloss + ": " + Translator.AssistantMessage_NothingMatched : Translator.AssistantMessage_NothingMatched);
                    break;
                case StepStatus.Failed:
                    failed = true;
                    lines.Add(string.Format(CultureInfo.CurrentCulture, Translator.AssistantPlan_StepFailed, step.N) + (step.Detail is { Length: > 0 } detail ? " " + SentenceStart(detail) : string.Empty));
                    break;
            }
        }

        var bubble = _host.Bubble;
        bubble.SuccessDismissMilliseconds = _defaultSuccessDismissMilliseconds;
        _planResult = string.Join("\n", lines);
        if (failed)
        {
            Fail(_planResult, canRetry: false);
        }
        else
        {
            bubble.Message = VoiceBubbleText.FromMarked(_planResult);
            Present(VoiceBubbleState.Success);
        }

        // Reported after the result is on screen: proposals ("Remember this?") may follow from here.
        try
        {
            await session.ReportAsync(outcome, cancellation.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "Could not report an assistant outcome to the runtime.");
        }
    }

    /// <summary>
    /// The runtime's "Remember this?": asked in the bubble while it is open, under the result of the plan it follows so
    /// that result stays readable; dismissing it declines.
    /// </summary>
    private async Task<bool> ProposeAsync(BrainProposal proposal, CancellationToken ct)
    {
        var text = await ProposalTextAsync(proposal).ConfigureAwait(false);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.Post(() =>
        {
            if (_disposed || State == VoiceBubbleState.Hidden)
            {
                answer.TrySetResult(false);
                return;
            }

            _proposalAnswer = answer;
            var bubble = _host.Bubble;
            bubble.ConfirmationText = VoiceBubbleText.FromMarked(string.IsNullOrEmpty(_planResult) ? text : _planResult + "\n\n" + text);
            bubble.ConfirmationGroups = null;
            bubble.ConfirmationSteps = null;
            bubble.ConfirmText = Translator.Buttons_Yes;
            bubble.DeclineText = Translator.Buttons_No;
            Present(VoiceBubbleState.Confirmation);
        });
        using var registration = ct.Register(() => answer.TrySetCanceled(ct));
        return await answer.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// A default's value is a device key ("calendar=Calendar:…"); the question names the calendar, list or account
    /// it points at instead.
    /// </summary>
    private async Task<string> ProposalTextAsync(BrainProposal proposal)
    {
        if (proposal.Kind != BrainEntryKind.Default)
        {
            var who = proposal.Subject.Name ?? proposal.Subject.Address ?? proposal.Subject.Text ?? proposal.Value;
            return string.Format(CultureInfo.CurrentCulture, Translator.AssistantProposal_Remember, proposal.SaidAs, who);
        }

        var separator = proposal.Value.IndexOf('=');
        var use = separator > 0 ? proposal.Value[..separator] : proposal.Value;
        var target = separator > 0 ? ItemRef.Parse(proposal.Value[(separator + 1)..]) : null;
        var name = proposal.SaidAs;
        if (target is { Kind: ItemKind.Account, AccountId: { } accountId })
        {
            try
            {
                var account = await _accountService.GetAccountAsync(accountId).ConfigureAwait(false);
                if (account is not null)
                    name = GetAccountTitle(account);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not read the account an assistant proposal names.");
            }
        }

        var format = use switch
        {
            "calendar" => Translator.AssistantProposal_DefaultCalendar,
            "task" or "taskList" => Translator.AssistantProposal_DefaultTaskList,
            _ => Translator.AssistantProposal_DefaultMailAccount,
        };
        return string.Format(CultureInfo.CurrentCulture, format, name);
    }

    private VoiceBubbleStepGroup ToBubbleGroup(MailAccount? account, IReadOnlyList<ResolvedStep> steps, IReadOnlyList<string> notices)
    {
        var bubbleSteps = steps
            .Select(static step => new VoiceBubbleStep(VoiceBubbleText.FromMarked(step.Gloss ?? step.Action.ToString()),
                CountLabel(step),
                step.N))
            .ToArray();
        if (account is null)
            return new VoiceBubbleStepGroup(VoiceBubbleStepGroupKind.None, null, null, Array.Empty<IAccountIconInfo>(), bubbleSteps, notices);

        var title = GetAccountTitle(account);
        return new VoiceBubbleStepGroup(
            VoiceBubbleStepGroupKind.Account,
            title,
            string.Equals(title, account.Address, StringComparison.OrdinalIgnoreCase) ? null : account.Address,
            new[] { ToIcon(account) },
            bubbleSteps,
            notices);
    }

    // Step details are written as fragments ("the mail isn't downloaded yet"); after "Step 1 failed." they start a sentence.
    private static string SentenceStart(string text)
        => char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    /// <summary>How many items a step acts on, and "Permanent" next to it for a change that cannot be undone: a permanent
    /// step never hides its count.</summary>
    private static string? CountLabel(ResolvedStep step)
    {
        var count = step.EstimatedCount is int known ? EstimatedCountText(known) : null;
        if (!step.Permanent)
            return count;

        return count is null ? Translator.AssistantPlan_Permanent : Translator.AssistantPlan_Permanent + " · " + count;
    }

    private static string EstimatedCountText(int count)
        => count == 1 ? Translator.AssistantPlan_EstimatedCount_One : string.Format(CultureInfo.CurrentCulture, Translator.AssistantPlan_EstimatedCount, count);

    private static string GetAccountTitle(MailAccount account)
        => !string.IsNullOrWhiteSpace(account.Name) ? account.Name
            : !string.IsNullOrWhiteSpace(account.SenderName) ? account.SenderName
            : account.Address ?? string.Empty;

    private IAccountIconInfo ToIcon(MailAccount account) => MailAccountIconInfoFactory.Create(account, _pictureStorage);

    /// <summary>The app lock refuses every request: the bubble says so instead of listening or running a plan.</summary>
    private bool ShowLockedIfLocked()
    {
        if (_appLock?.IsLocked != true)
            return false;

        if (_proposalAnswer is { } proposal)
        {
            _proposalAnswer = null;
            proposal.TrySetResult(false);
        }

        EndRequest();
        ClearSelection();
        if (State == VoiceBubbleState.Hidden)
            _host.Show(_preferences.VoiceBubblePosition);
        Fail(Translator.AppLock_OpenToUnlock, canRetry: false);
        return true;
    }

    /// <summary>
    /// Shows why the request ended. Nothing is sent again by itself: Try again (when offered) sends the same words only
    /// when <paramref name="retrySends"/>, otherwise it puts them back in the box.
    /// </summary>
    private void Fail(string message, bool canRetry, bool retrySends = false)
    {
        var bubble = _host.Bubble;
        bubble.Message = VoiceBubbleText.FromMarked(message);
        bubble.WorkingText = string.Empty;
        bubble.CanRetry = canRetry;
        _retrySends = canRetry && retrySends;
        Present(VoiceBubbleState.Failed);
    }

    private void Close()
    {
        if (_proposalAnswer is { } proposal)
        {
            // "No" on "Remember this?" only declines the proposal; the result already shown stays.
            _proposalAnswer = null;
            proposal.TrySetResult(false);
            if (State == VoiceBubbleState.Confirmation)
            {
                Present(VoiceBubbleState.Hidden);
                return;
            }
        }

        EndRequest();
        ClearSelection();
        if (State == VoiceBubbleState.Hidden)
            _host.Hide();
        else
            Present(VoiceBubbleState.Hidden);
    }

    /// <summary>Cancels the request in flight: the provider's answer, if it still comes, is dropped.</summary>
    private void EndRequest()
    {
        EndQuestions();
        if (_proposalAnswer is { } staleProposal)
        {
            // A new request, a close or a dismissal ends an open "Remember this?": its Yes must never take the next plan's.
            _proposalAnswer = null;
            staleProposal.TrySetResult(false);
        }

        _plan = null;
        _planResult = null;
        _riskAcceptedSteps = null;
        _followUp = null;
        _retrySends = false;

        var cancellation = _requestCancellation;
        _requestCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private void Present(VoiceBubbleState state) => _host.Bubble.Present(state);

    private void BubbleSendRequested(object? sender, EventArgs e) => Send();

    /// <summary>
    /// Cancel while the request is read stops it and puts the words back in the box, to send again or close. Cancel
    /// while a confirmed plan runs stops the remaining steps and closes. Anywhere else it closes.
    /// </summary>
    private void BubbleCancelRequested(object? sender, EventArgs e)
    {
        if (State == VoiceBubbleState.Analyzing && !_isRunningPlan && _proposalAnswer is null && _composed.Trim().Length > 0)
        {
            StartComposing(_composed);
            return;
        }

        Close();
    }

    private void BubbleConfirmRequested(object? sender, EventArgs e) => Confirm();

    private void BubbleRetryRequested(object? sender, EventArgs e)
    {
        if (ShowLockedIfLocked())
            return;

        if (_retrySends && _composed.Trim().Length > 0)
            SendTyped();
        else
            StartComposing(_composed);
    }

    private void BubbleComposedTextChanged(object? sender, string text) => _composed = text ?? string.Empty;

    private void BubbleDismissed(object? sender, EventArgs e)
    {
        EndRequest();
        ClearSelection();
    }

    private void BubbleExitCompleted(object? sender, EventArgs e)
    {
        if (State == VoiceBubbleState.Hidden)
            _host.Hide();
    }
}
