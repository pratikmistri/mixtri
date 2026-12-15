using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mixtri.Core.Timeline;
using Windows.System;

namespace Mixtri_App.Pages;

/// <summary>
/// Pro-editor keyboard workflow (Premiere / Final Cut muscle memory): add text at the
/// playhead, J/K/L transport, Q/W trim-to-playhead, split aliases, timeline zoom keys,
/// copy / paste / duplicate of text items and paste-style.
/// </summary>
public sealed partial class EditorPage
{
    /// <summary>Copied text LOOK for Ctrl+Alt+V (paste style).</summary>
    private TimelineSegment? _textStyleClipboard;

    private const VirtualKey OemPlus = (VirtualKey)187;
    private const VirtualKey OemMinus = (VirtualKey)189;
    private const VirtualKey OemQuestion = (VirtualKey)191;

    private void RegisterProShortcuts()
    {
        Add(VirtualKey.T, VirtualKeyModifiers.None, () => AddTextOverlayAtPlayhead(beginEdit: true));
        Add(VirtualKey.T, VirtualKeyModifiers.Shift, () => AddTextSlideAtPlayhead(beginEdit: true));

        Add(VirtualKey.J, VirtualKeyModifiers.None, ShuttleBack);
        Add(VirtualKey.K, VirtualKeyModifiers.None, () => Preview.Pause());
        Add(VirtualKey.L, VirtualKeyModifiers.None, () => { if (!Preview.IsPlaying) Preview.Play(); });

        Add(VirtualKey.Q, VirtualKeyModifiers.None, () => TrimSegmentToPlayhead(fromStart: true));
        Add(VirtualKey.W, VirtualKeyModifiers.None, () => TrimSegmentToPlayhead(fromStart: false));
        Add(VirtualKey.Delete, VirtualKeyModifiers.Shift, DeleteSelection);

        // Split aliases: Premiere (Ctrl+K) and Final Cut (Cmd/Ctrl+B), next to the existing S.
        Add(VirtualKey.K, VirtualKeyModifiers.Control, SplitAtPlayhead);
        Add(VirtualKey.B, VirtualKeyModifiers.Control, SplitAtPlayhead);

        Add(OemPlus, VirtualKeyModifiers.None, () => Timeline.ZoomStep(zoomIn: true));
        Add(VirtualKey.Add, VirtualKeyModifiers.None, () => Timeline.ZoomStep(zoomIn: true));
        Add(OemMinus, VirtualKeyModifiers.None, () => Timeline.ZoomStep(zoomIn: false));
        Add(VirtualKey.Subtract, VirtualKeyModifiers.None, () => Timeline.ZoomStep(zoomIn: false));
        Add(VirtualKey.Z, VirtualKeyModifiers.Shift, () => Timeline.ZoomToFit());

        Add(VirtualKey.C, VirtualKeyModifiers.Control, CopySelection);
        Add(VirtualKey.V, VirtualKeyModifiers.Control, PasteAtPlayhead);
        Add(VirtualKey.D, VirtualKeyModifiers.Control, DuplicateSelection);
        Add(VirtualKey.C, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, CopySelectedTextStyle);
        Add(VirtualKey.V, VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu, PasteTextStyle);

        Add(OemQuestion, VirtualKeyModifiers.Shift, ShowShortcutSheet);
        Add(VirtualKey.F1, VirtualKeyModifiers.None, ShowShortcutSheet);

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (sender, args) =>
            {
                if (IsFocusOnInteractiveControl(sender.Key)) return;
                action();
                args.Handled = true;
            };
            KeyboardAccelerators.Add(accelerator);
        }
    }

    private void SplitAtPlayhead()
    {
        if (Timeline.SelectedInsertedAudioTrackId is { } audioTrackId)
        {
            SplitInsertedAudioTrack(audioTrackId);
            return;
        }
        ViewModel.SplitAtPlayheadCommand.Execute(null);
    }

    /// <summary>
    /// J: there is no reverse playback, so J pauses and steps back one second per press —
    /// the closest useful equivalent for finding an edit point.
    /// </summary>
    private void ShuttleBack()
    {
        var target = Timeline.PlayheadPosition - TimeSpan.FromSeconds(1);
        SeekPreviewAndTimeline(target < TimeSpan.Zero ? TimeSpan.Zero : target);
    }

    /// <summary>
    /// Q / W: ripple-trim the base-track clip under the playhead so its start (Q) or end (W)
    /// lands on the playhead — trim without dragging an edge.
    /// </summary>
    private void TrimSegmentToPlayhead(bool fromStart)
    {
        var model = ViewModel.Model;
        var playhead = Timeline.PlayheadPosition;
        var segment = model.BaseSegments.FirstOrDefault(s => playhead > s.Start && playhead < s.End);
        if (segment is null)
        {
            ShowEditorMessage("Place the playhead inside a clip to trim it to the playhead.", InfoBarSeverity.Informational);
            return;
        }

        var newDuration = fromStart ? segment.End - playhead : playhead - segment.Start;
        if (newDuration < TrimSegmentEdgeOperation.MinDuration) return;

        var segmentStart = segment.Start;
        OnSegmentTrimRequested(this, (segment.Id, fromStart, newDuration));

        // A head trim ripples the clip left; keep the playhead on the new cut, like Premiere.
        if (fromStart)
            SeekPreviewAndTimeline(segmentStart);
        Timeline.Refresh();
    }

    // ── Add text at the playhead ──

    private void AddTextOverlayAtPlayhead(bool beginEdit)
    {
        // The insert can be a no-op (playhead over a slide or a gap), and a previously selected
        // overlay must not be mistaken for the new one — so detect creation by id.
        var before = ViewModel.Model.TextOverlays.Select(o => o.Id).ToHashSet();
        AddTextOverlay_Click(this, new RoutedEventArgs());
        var created = ViewModel.Model.TextOverlays.FirstOrDefault(o => !before.Contains(o.Id));
        if (beginEdit && created is not null)
            BeginInlineTextEditSoon(created.Id);
    }

    private void AddTextSlideAtPlayhead(bool beginEdit)
    {
        var before = ViewModel.Model.Segments.Select(s => s.Id).ToHashSet();
        AddTextSlide_Click(this, new RoutedEventArgs());
        var slide = ViewModel.Model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => !before.Contains(s.Id));
        if (!beginEdit || slide is null) return;

        // The slide starts with its text still animating in; park the playhead where the text
        // is fully shown so the in-place editor has something to sit on.
        var visibleAt = slide.Start + slide.ResolveTextInStart() + slide.ResolveTextInDuration()
            + TimeSpan.FromMilliseconds(50);
        if (visibleAt >= slide.End) visibleAt = slide.Start + TimeSpan.FromTicks(slide.Duration.Ticks / 2);
        SeekPreviewAndTimeline(visibleAt);
        BeginInlineTextEditSoon(slide.Id);
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _pendingInlineEditTimer;

    /// <summary>How often a pending inline-edit request checks whether its item is on screen.</summary>
    private static readonly TimeSpan InlineEditPollInterval = TimeSpan.FromMilliseconds(60);

    /// <summary>How long a pending inline-edit request waits for the preview before giving up.</summary>
    private static readonly TimeSpan InlineEditWaitLimit = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Opens the in-place text editor on <paramref name="itemId"/> once the preview has laid
    /// it out, so typing immediately replaces the placeholder text (select-all). One pending
    /// request at a time, and never re-entered on an edit already in progress: re-entering
    /// would recapture the half-typed text as the "original" Escape restores.
    /// </summary>
    /// <remarks>
    /// The preview render that puts the new item on screen is asynchronous and can take
    /// longer than any fixed delay (a cold decoder, a busy machine), so the request polls
    /// until the item is the preview's edit target rather than firing once and giving up.
    /// It is dropped when the timeline is swapped for another project's, the item is gone,
    /// playback starts, another edit begins, the page unloads, or the wait runs out.
    /// </remarks>
    private void BeginInlineTextEditSoon(string itemId)
    {
        _pendingInlineEditTimer?.Stop();
        var timer = DispatcherQueue.CreateTimer();
        _pendingInlineEditTimer = timer;
        var model = ViewModel.Model;
        var deadline = DateTime.UtcNow + InlineEditWaitLimit;
        timer.Interval = InlineEditPollInterval;
        timer.IsRepeating = true;
        timer.Tick += (t, _) =>
        {
            if (!ReferenceEquals(_pendingInlineEditTimer, t))
            {
                t.Stop();
                return;
            }

            bool itemStillThere = ReferenceEquals(ViewModel.Model, model) &&
                (model.TextOverlays.Any(o => o.Id == itemId) || model.Segments.Any(s => s.Id == itemId));
            if (_pageUnloaded || Preview.IsPlaying || _editingTextId is not null ||
                !itemStillThere || DateTime.UtcNow > deadline)
            {
                t.Stop();
                _pendingInlineEditTimer = null;
                return;
            }

            // Only the item just created — never whatever else happens to be under the
            // playhead. Not on screen yet: keep waiting for the preview to catch up.
            if (GetActiveEditTargetForNewGesture()?.Id != itemId) return;

            t.Stop();
            _pendingInlineEditTimer = null;
            EnterTextEdit();
        };
        timer.Start();
    }

    private TextSlideSegment? SelectedTextSlide()
    {
        var model = ViewModel.Model;
        var id = _selectedTextSlideId ?? Timeline.SelectedSegmentId;
        return id is null ? null : model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == id);
    }

    /// <summary>The selected text item: an overlay wins over a slide (it is the more specific).</summary>
    private TimelineSegment? SelectedTextItem() => (TimelineSegment?)SelectedTextOverlay() ?? SelectedTextSlide();

    // ── Paste style ──

    private void CopySelectedTextStyle()
    {
        if (SelectedTextItem() is not { } item)
        {
            ShowEditorMessage("Select a text overlay or text slide to copy its style.", InfoBarSeverity.Informational);
            return;
        }
        _textStyleClipboard = item with { };
        ShowEditorMessage("Style copied. Select another text item and press Ctrl+Alt+V to apply it.",
            InfoBarSeverity.Success);
    }

    private void PasteTextStyle()
    {
        switch (_textStyleClipboard, SelectedTextItem())
        {
            case (TextOverlaySegment source, TextOverlaySegment target):
                ApplyOverlayStyle(source, [target.Id], "Paste Text Style");
                break;
            case (TextSlideSegment source, TextSlideSegment target):
                ApplySlideStyle(source, [target.Id], "Paste Text Slide Style");
                break;
            case (null, _):
                ShowEditorMessage("Copy a style first with Ctrl+Alt+C.", InfoBarSeverity.Informational);
                break;
            default:
                ShowEditorMessage("Paste style onto the same kind of item (overlay to overlay, slide to slide).",
                    InfoBarSeverity.Informational);
                break;
        }
    }

    private void ApplyOverlayStyle(TextOverlaySegment source, IReadOnlyList<string> targetIds, string description)
    {
        ViewModel.UndoRedoManager.Execute(new ApplyTextOverlayStyleOperation(source, targetIds, description));
        if (SelectedTextOverlay() is { } selected)
            SyncTextOverlayUI(selected.Id);
        Timeline.InvalidateAllCanvases();
        RefreshOverlayPreview();
    }

    private void ApplySlideStyle(TextSlideSegment source, IReadOnlyList<string> targetIds, string description)
    {
        ViewModel.UndoRedoManager.Execute(new ApplyTextSlideStyleOperation(source, targetIds, description));
        if (SelectedTextSlide() is { } selected)
            ShowTextSlidePanel(selected);
        Timeline.InvalidateAllCanvases();
        InvalidatePreview();
    }

    /// <summary>Applies the selected slide's look to every text slide in the project.</summary>
    private void ApplySlideStyleToAll_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTextSlide() is not { } source) return;
        var ids = ViewModel.Model.Segments.OfType<TextSlideSegment>().Select(s => s.Id).ToList();
        ApplySlideStyle(source, ids, "Apply Slide Style to All");
        ShowEditorMessage($"Applied this style to {ids.Count} text slide{(ids.Count == 1 ? "" : "s")}.", InfoBarSeverity.Success);
    }

    /// <summary>Applies the selected overlay's look to every text overlay in the project.</summary>
    private void ApplyOverlayStyleToAll_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTextOverlay() is not { } source) return;
        var ids = ViewModel.Model.TextOverlays.Select(o => o.Id).ToList();
        ApplyOverlayStyle(source, ids, "Apply Overlay Style to All");
        ShowEditorMessage($"Applied this style to {ids.Count} text overlay{(ids.Count == 1 ? "" : "s")}.", InfoBarSeverity.Success);
    }

    // ── Shortcut sheet ──

    private void ShortcutSheet_Click(object sender, RoutedEventArgs e) => ShowShortcutSheet();

    private void ShowShortcutSheet()
    {
        EditorTip.Title = "Keyboard shortcuts";
        EditorTip.Subtitle =
            "Space / K / L   Play, pause, play\n" +
            "J   Step back 1s\n" +
            "←/→   Frame step  ·  Shift ±1s  ·  Alt prev/next clip\n" +
            "Home / End   Start / end\n" +
            "S, Ctrl+K, Ctrl+B   Split at playhead\n" +
            "Q / W   Trim clip start / end to playhead\n" +
            "Del, Shift+Del   Delete selection (ripple)\n" +
            "T / Shift+T   Add text overlay / text slide at playhead\n" +
            "Ctrl+C / V / D   Copy / paste / duplicate text\n" +
            "Ctrl+Alt+C / V   Copy / paste text style\n" +
            "= / -   Zoom timeline  ·  Shift+Z   Zoom to fit\n" +
            "Ctrl+Z / Y   Undo / redo  ·  Ctrl+S   Save";
        EditorTip.IsOpen = true;
    }
}
