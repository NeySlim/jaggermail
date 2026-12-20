using Wino.Core.Domain;
using Wino.Core.Domain.Enums;
using Wino.Mail.ViewModels.Intelligence;
using Wino.Presentation.Linux;

namespace Wino.Mail.Linux.Views.Mail;

/// <summary>
/// What the reader shows under the Wino Intelligence header for on-device work: the question before language files are
/// downloaded (languages, size, Mozilla; Download and translate, Not now), the download progress with Cancel, the
/// translation outcome line (errors, a canceled download, "Translated on this device") while the header's own translation
/// panel does not show it, and the key-sentences card. It only renders <see cref="WinoIntelligenceHeaderPresenter"/>
/// state; the reader forwards the three button events to the presenter's commands.
/// </summary>
internal sealed class ReaderIntelligenceExtras : IDisposable
{
    private readonly List<IDisposable> _subscriptions = [];
    private readonly Gtk.Box _root = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _consentCard = Card();
    private readonly Gtk.Label _consentTitle = Text("heading");
    private readonly Gtk.Label _consentText = Text();
    private readonly Gtk.Button _accept = Gtk.Button.NewWithLabel(string.Empty);
    private readonly Gtk.Button _decline = Gtk.Button.NewWithLabel(string.Empty);
    private readonly Gtk.Box _downloadCard = Card();
    private readonly Gtk.ProgressBar _progress = Gtk.ProgressBar.New();
    private readonly Gtk.Label _downloadText = Text("dim-label");
    private readonly Gtk.Button _cancelDownload = Gtk.Button.NewWithLabel(string.Empty);
    private readonly Gtk.Box _outcomeRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _outcomeIcon = WinoIcons.Label(WinoIconGlyph.Info, 13);
    private readonly Gtk.Label _outcomeText = Text();
    private readonly Gtk.Box _keySentencesCard = Card();
    private readonly Gtk.Label _keySentencesTitle = Text("heading");
    private readonly Gtk.Label _keySentencesNote = Text("caption", "dim-label");
    private readonly Gtk.Box _keySentencesList = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private string[] _sentences = [];
    private WinoIconGlyph _outcomeGlyph = WinoIconGlyph.Info;
    private bool _disposed;

    public ReaderIntelligenceExtras()
    {
        WinoLiveObjects.Track(this);

        // Consent: asked once, inside the reader, before anything is downloaded.
        var consentIcon = WinoIcons.Label(WinoIconGlyph.ArrowDownload, 16);
        consentIcon.AddCssClass("accent");
        consentIcon.SetValign(Gtk.Align.Start);
        var consentHeading = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        consentHeading.Append(consentIcon);
        consentHeading.Append(_consentTitle);
        _accept.AddCssClass("suggested-action");
        var consentButtons = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        consentButtons.SetHalign(Gtk.Align.End);
        consentButtons.Append(_decline);
        consentButtons.Append(_accept);
        _consentCard.Append(consentHeading);
        _consentCard.Append(_consentText);
        _consentCard.Append(consentButtons);
        _consentCard.AccessibleRole = Gtk.AccessibleRole.Group;
        _subscriptions.Add(GtkSignals.OnClicked(_accept, () => AcceptRequested?.Invoke()));
        _subscriptions.Add(GtkSignals.OnClicked(_decline, () => DeclineRequested?.Invoke()));

        // Download: progress, "x of y MB" and Cancel.
        _progress.SetHexpand(true);
        _progress.SetValign(Gtk.Align.Center);
        _downloadText.SetHexpand(true);
        var downloadRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        downloadRow.Append(_downloadText);
        downloadRow.Append(_cancelDownload);
        _downloadCard.Append(_progress);
        _downloadCard.Append(downloadRow);
        _downloadCard.AccessibleRole = Gtk.AccessibleRole.Group;
        _subscriptions.Add(GtkSignals.OnClicked(_cancelDownload, () => CancelDownloadRequested?.Invoke()));

        // Outcome: errors, a canceled download, and the on-device note of an applied translation.
        _outcomeIcon.SetValign(Gtk.Align.Start);
        _outcomeText.SetSelectable(true);
        // Selectable labels take the focus and select their text when a dialog returns it; the reader subject does the same.
        _outcomeText.SetFocusable(false);
        _outcomeText.SetHexpand(true);
        _outcomeRow.Append(_outcomeIcon);
        _outcomeRow.Append(_outcomeText);
        _outcomeRow.SetMarginStart(4);
        _outcomeRow.SetMarginEnd(4);

        // Key sentences: copied word for word from the message, plain text, never markup.
        var keyIcon = WinoIcons.Label(WinoIconGlyph.TextQuote, 16);
        keyIcon.AddCssClass("accent");
        var keyHeading = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        keyHeading.Append(keyIcon);
        keyHeading.Append(_keySentencesTitle);
        _keySentencesCard.Append(keyHeading);
        _keySentencesCard.Append(_keySentencesNote);
        _keySentencesCard.Append(_keySentencesList);
        _keySentencesCard.AccessibleRole = Gtk.AccessibleRole.Group;

        foreach (var part in (Gtk.Widget[])[_consentCard, _downloadCard, _outcomeRow, _keySentencesCard])
        {
            part.SetVisible(false);
            _root.Append(part);
        }
        _root.SetVisible(false);
    }

    public Gtk.Widget Root => _root;

    public event Action? AcceptRequested;

    public event Action? DeclineRequested;

    public event Action? CancelDownloadRequested;

    /// <summary>True when something in this panel is shown.</summary>
    public bool HasContent => _root.GetVisible();

    /// <summary>
    /// Copies the presenter's state. <paramref name="headerShowsTranslationStatus"/> is true while the header's translation
    /// panel already prints <see cref="WinoIntelligenceHeaderPresenter.TranslationStatusText"/>, so it is not printed twice.
    /// </summary>
    public void Apply(WinoIntelligenceHeaderPresenter presenter, bool headerShowsTranslationStatus)
    {
        if (_disposed) return;

        var consent = presenter.IsTranslationConsentVisible;
        _consentTitle.SetText(presenter.TranslationConsentTitle);
        _consentText.SetText(presenter.TranslationConsentText ?? string.Empty);
        SetButton(_accept, presenter.TranslationConsentAcceptText);
        SetButton(_decline, presenter.TranslationConsentDeclineText);
        WinoA11y.Rename(_consentCard, presenter.TranslationConsentTitle);
        _consentCard.SetVisible(consent);

        var downloading = presenter.IsTranslationDownloading;
        _progress.SetFraction(Math.Clamp(presenter.TranslationDownloadProgress, 0, 1));
        _downloadText.SetText(presenter.TranslationDownloadText ?? string.Empty);
        WinoA11y.Rename(_progress, presenter.TranslationDownloadText ?? string.Empty);
        WinoA11y.Rename(_downloadCard, presenter.TranslationDownloadText ?? string.Empty);
        SetButton(_cancelDownload, presenter.CancelTranslationDownloadText);
        _downloadCard.SetVisible(downloading);

        var status = presenter.TranslationStatusText ?? string.Empty;
        var error = presenter.HasTranslationError;
        // A result that is not applied (Show original) says nothing here; its status still names the translation.
        var outcome = !consent && !downloading && !headerShowsTranslationStatus && !presenter.IsTranslationBusy && status.Length > 0
            && (error || !presenter.HasTranslationResult || presenter.IsTranslationApplied);
        _outcomeText.SetText(status);
        WinoA11y.Rename(_outcomeText, status);
        SetOutcomeStyle(error ? WinoIconGlyph.Warning : presenter.IsTranslatedOnDevice && presenter.HasTranslationResult ? WinoIconGlyph.Laptop : WinoIconGlyph.Info, error);
        _outcomeRow.SetVisible(outcome);

        var keySentences = presenter.IsKeySentencesVisible;
        _keySentencesTitle.SetText(presenter.KeySentencesTitle);
        _keySentencesNote.SetText(presenter.KeySentencesNote);
        WinoA11y.Rename(_keySentencesCard, presenter.KeySentencesTitle);
        SetSentences(keySentences ? presenter.KeySentences ?? [] : []);
        _keySentencesCard.SetVisible(keySentences && _sentences.Length > 0);

        _root.SetVisible(_consentCard.GetVisible() || _downloadCard.GetVisible() || _outcomeRow.GetVisible() || _keySentencesCard.GetVisible());
    }

#if DEBUG
    /// <summary>One line describing what is shown, for Debug actions.</summary>
    public string Describe()
        => $"extras={_root.GetVisible()} consent={_consentCard.GetVisible()} consentText=\"{_consentText.GetText()}\" accept=\"{_accept.GetLabel()}\" "
            + $"decline=\"{_decline.GetLabel()}\" download={_downloadCard.GetVisible()} progress={_progress.GetFraction():0.00} downloadText=\"{_downloadText.GetText()}\" "
            + $"cancelDownload=\"{_cancelDownload.GetLabel()}\" outcome={_outcomeRow.GetVisible()} outcomeIcon={_outcomeGlyph} "
            + $"outcomeError={_outcomeText.HasCssClass("error")} outcomeText=\"{_outcomeText.GetText()}\" keySentences={_keySentencesCard.GetVisible()} "
            + $"keyTitle=\"{_keySentencesTitle.GetText()}\" keyNote=\"{_keySentencesNote.GetText()}\" sentences={_sentences.Length}";
#endif

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        AcceptRequested = null;
        DeclineRequested = null;
        CancelDownloadRequested = null;
        foreach (var subscription in _subscriptions) subscription.Dispose();
        _subscriptions.Clear();
    }

    private void SetSentences(string[] sentences)
    {
        if (sentences.AsSpan().SequenceEqual(_sentences)) return;
        _sentences = [.. sentences];
        while (_keySentencesList.GetFirstChild() is { } child) _keySentencesList.Remove(child);
        foreach (var sentence in _sentences)
        {
            var bullet = Gtk.Label.New("•");
            bullet.AddCssClass("dim-label");
            bullet.SetValign(Gtk.Align.Start);
            var text = Text();
            text.SetText(sentence);
            text.SetSelectable(true);
            text.SetFocusable(false);
            text.SetHexpand(true);
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            row.Append(bullet);
            row.Append(text);
            _keySentencesList.Append(row);
        }
    }

    private void SetOutcomeStyle(WinoIconGlyph glyph, bool error)
    {
        if (glyph != _outcomeGlyph)
        {
            _outcomeGlyph = glyph;
            WinoIcons.SetGlyph(_outcomeIcon, WinoIcons.Glyph(glyph));
        }
        foreach (var widget in (Gtk.Widget[])[_outcomeIcon, _outcomeText])
        {
            if (error)
            {
                widget.AddCssClass("error");
                widget.RemoveCssClass("dim-label");
            }
            else
            {
                widget.RemoveCssClass("error");
                widget.AddCssClass("dim-label");
            }
        }
    }

    private static void SetButton(Gtk.Button button, string text)
    {
        if (button.GetLabel() == text) return;
        button.SetLabel(text);
        WinoA11y.Rename(button, text);
    }

    /// <summary>The Wino Intelligence header's frame and body padding, so these cards read as part of the same family.</summary>
    private static Gtk.Box Card()
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        card.AddCssClass("wino-intelligence-header");
        card.AddCssClass("wino-intelligence-header-body");
        return card;
    }

    private static Gtk.Label Text(params string[] classes)
    {
        var label = Gtk.Label.New(string.Empty);
        label.SetUseMarkup(false);
        label.SetXalign(0);
        label.SetWrap(true);
        label.SetWrapMode(Pango.WrapMode.WordChar);
        foreach (var css in classes) label.AddCssClass(css);
        return label;
    }
}
