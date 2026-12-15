using System.ComponentModel;
using System.Globalization;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mixtri.Core.Audio;
using Mixtri.Core.Capture;
using Mixtri.Core.Export;
using Mixtri.Core.Media;
using Mixtri.Core.Models;
using Mixtri.Core.Processing;
using Mixtri.Core.Projects;
using Mixtri.Core.Settings;
using Mixtri.Core.Timeline;
using Mixtri_App.Controls;
using Mixtri_App.Helpers;
using Mixtri_App.Services;
using Mixtri_App.ViewModels;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace Mixtri_App.Pages;

public sealed partial class EditorPage
{
    /// <summary>
    /// Guards the export format radio buttons while their state is being pushed from
    /// the view model, so the resulting Checked events don't write back.
    /// </summary>
    private bool _suppressExportFormatSync;

    private void UndoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        if (ViewModel.CanUndo)
        {
            ViewModel.UndoCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void RedoAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        if (ViewModel.CanRedo)
        {
            ViewModel.RedoCommand.Execute(null);
            args.Handled = true;
        }
    }

    private void SplitAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        // A selected inserted audio block claims the split, so the same key cuts whichever
        // track the user is actually working on rather than always the primary video.
        if (Timeline.SelectedInsertedAudioTrackId is { } audioTrackId)
        {
            SplitInsertedAudioTrack(audioTrackId);
            args.Handled = true;
            return;
        }

        ViewModel.SplitAtPlayheadCommand.Execute(null);
        args.Handled = true;
    }

    private void DeleteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        DeleteSelection();
        args.Handled = true;
    }

    /// <summary>
    /// Toolbar counterpart of the Delete accelerator. Bound to a Click handler rather than to
    /// <see cref="EditorViewModel.DeleteSelectedCommand"/> because that command only knows the
    /// legacy <c>TimelineModel.Clips</c> list, which the segment-based editor never populates —
    /// so the button did nothing at all for a recorded or imported clip.
    /// </summary>
    private void DeleteSelected_Click(object sender, RoutedEventArgs e) => DeleteSelection();

    /// <summary>
    /// Removes whatever the user is currently working on, in the order the timeline layers it:
    /// an inserted audio block, a camera move, a text overlay, a zoom, then the selected
    /// primary-track segment. With nothing selected nothing is deleted.
    /// </summary>
    private void DeleteSelection()
    {
        // If an inserted voice-over/music block is selected, remove it.
        if (Timeline.SelectedInsertedAudioTrackId is { } audioTrackId)
        {
            DeleteInsertedAudioTrack(audioTrackId);
            return;
        }

        // If a camera segment is selected, remove it.
        if (Timeline.SelectedCameraSegmentId is { } cameraSegId)
        {
            DeleteCameraSegment(cameraSegId);
            return;
        }

        // If a text overlay is selected, remove it.
        if (Timeline.SelectedTextOverlayId is { } overlayId)
        {
            DeleteTextOverlay(overlayId);
            return;
        }

        // If a cursor keyframe (mouse-move anchor) is selected on the cursor lane, remove it.
        if (Timeline.SelectedCursorAnchorId is { } cursorAnchorId)
        {
            RemoveCursorAnchor(cursorAnchorId);
            return;
        }

        // If a click marker is selected on the cursor lane, disable it. Ordered next to the
        // cursor anchor for the same reason it sits beside it on the lane: both are the most
        // specific, most recently touched thing there, and a selected marker must win over the
        // zoom or segment that also spans that instant.
        if (Timeline.SelectedClickTicks is not null && Timeline.RequestSelectedClickDisabled(true))
            return;

        // If a zoom segment is selected, remove it instead of deleting a clip segment
        if (Timeline.SelectedZoomKeyframeId is { } selectedId)
        {
            var operation = new RemoveZoomKeyframeOperation(selectedId);
            ViewModel.UndoRedoManager.Execute(operation);
            Timeline.ClearZoomSelection();
            UpdateZoomPanelVisibility();
            return;
        }

        // If a primary-track segment is selected, ripple-delete it. The timeline control owns
        // this selection; the page's mirror is only a fallback for the rare selection set
        // before the control was told about it.
        var selectedSegmentId = Timeline.SelectedSegmentId ?? _selectedPrimarySegmentId;
        if (selectedSegmentId is { } segId &&
            ViewModel.Model.Segments.Any(s => s.Id == segId))
        {
            DeletePrimarySegment(segId);
            return;
        }

        // Nothing selected: do NOT fall back to the segment under the playhead. A stray Delete
        // (focus left on some control, a selection just cleared by undo) used to ripple-delete
        // whatever clip the preview happened to show. Say why nothing happened instead.
        if (ViewModel.Model.Segments.Count > 0)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write(
                "Editor", "delete resolved no target: nothing selected");
            ShowEditorMessage("Select a clip, overlay or zoom on the timeline to delete it.",
                InfoBarSeverity.Informational);
            return;
        }

        ViewModel.DeleteSelectedCommand.Execute(null);
    }

    private void CutAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        CutSelection();
        args.Handled = true;
    }

    private void CutSelection_Click(object sender, RoutedEventArgs e) => CutSelection();

    /// <summary>
    /// Cut copies the selected item to the timeline clipboard and then removes it through the
    /// same path Delete uses (a ripple delete for a segment), so Ctrl+X then Ctrl+V moves it.
    /// </summary>
    /// <remarks>
    /// <para>Only a copyable selection is cut. A cursor point or click marker is deletable but
    /// not copyable; cutting one would delete it while Ctrl+V pasted whatever unrelated item
    /// the clipboard still held. That holds on a timeline with no video segments too (a music
    /// bed or overlay left after the last clip was deleted): the selection is routed through
    /// DeleteSelection there as well, or the cut would copy without removing and Ctrl+V would
    /// duplicate instead of move.</para>
    /// <para>Cutting the ONLY clip of a project with nothing else on its timeline copies it
    /// but leaves it in place. Removing it would close the project and replace its undo
    /// history (see ConfirmProjectClosingDeleteAsync), so Ctrl+V could not paste it back and
    /// Ctrl+Z could not restore it. Delete stays the deliberate, confirmed way to do that.</para>
    /// <para>The legacy <see cref="EditorViewModel.CutSelectionCommand"/> must not be let
    /// anywhere near a segment timeline: finding no clips to cut, it FABRICATES one spanning
    /// the whole duration, which switches the timeline into legacy clip rendering the segment
    /// editor never otherwise uses. It runs only when nothing copyable is selected and the
    /// timeline has no segments at all.</para>
    /// </remarks>
    private void CutSelection()
    {
        if (DeleteTargetIsUncopyable())
        {
            ShowEditorMessage("Cursor points and click markers can't be cut. Press Delete to remove one.",
                InfoBarSeverity.Informational);
            return;
        }

        var model = ViewModel.Model;
        if (SelectedClipboardItem() is not { } item)
        {
            if (model.Segments.Count > 0)
            {
                CopySelection(); // says what can be selected; there is nothing to remove
                return;
            }

            ViewModel.CutSelectionCommand.Execute(null);
            return;
        }

        bool cutWouldCloseProject =
            item is TimelineSegment cut &&
            model.Segments.Any(s => s.Id == cut.Id) &&
            model.Segments.Count <= 1 &&
            !model.HasNonSegmentContent;

        CopySelection();

        if (cutWouldCloseProject)
        {
            ShowEditorMessage(
                "Copied. The only clip stays in place, since cutting it would close the project. Press Delete to remove it.",
                InfoBarSeverity.Informational);
            return;
        }

        DeleteSelection();
    }

    private async void SaveAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await SaveProjectAsync(forcePrompt: false);
    }

    private async void SaveAsAccelerator_Invoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await SaveProjectAsync(forcePrompt: true);
    }

    private void PlayPauseAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key))
        {
            return;
        }

        if (Preview.IsPlaying)
        {
            Preview.Pause();
        }
        else
        {
            Preview.Play();
        }
        args.Handled = true;
    }

    private void GoToStartAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        GoToStart();
        args.Handled = true;
    }

    private void GoToEndAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsFocusOnInteractiveControl(sender.Key)) return;

        GoToEnd();
        args.Handled = true;
    }

    private void GoToStart() => SeekPreviewAndTimeline(TimeSpan.Zero);

    private void GoToEnd()
    {
        var model = ViewModel.Model;
        var duration = model.DisplayDuration;
        if (duration <= TimeSpan.Zero)
        {
            SeekPreviewAndTimeline(TimeSpan.Zero);
            return;
        }

        var fps = model.Fps > 0 ? model.Fps : 30;
        var target = duration - TimeSpan.FromSeconds(1.0 / fps);
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        SeekPreviewAndTimeline(target);
    }

    private void SeekPreviewAndTimeline(TimeSpan target)
    {
        Preview.Pause();
        Timeline.PlayheadPosition = target;
        Preview.PlayheadPosition = target;
        ViewModel.Model.PlayheadPosition = target;
        _ = UpdatePreviewFrameAsync(target, force: true);
    }

    /// <summary>
    /// Whether the focused element should keep <paramref name="key"/> for itself instead of
    /// the page shortcut. Deliberately narrow: treating every button as "interactive" left
    /// all shortcuts dead after any toolbar click, since the clicked button kept focus.
    /// <list type="bullet">
    /// <item>Text entry (TextBox, RichEditBox, PasswordBox, NumberBox, AutoSuggestBox) and
    /// open flyouts/menus keep every key.</item>
    /// <item>A ComboBox keeps keys while its dropdown is open, or Space when it was reached
    /// by keyboard (Space opens it).</item>
    /// <item>A Slider keeps its navigation keys (arrows, Home/End, PageUp/Down) only when it
    /// was reached by keyboard; after a mouse drag Home/End still seek the playhead.</item>
    /// <item>Buttons, toggles and checkboxes keep Space/Enter only when reached by keyboard —
    /// a user who tabbed to one means to activate it.</item>
    /// <item>A list (the wallpaper grid) never lets Delete reach the timeline, and keeps its
    /// navigation keys when reached by keyboard.</item>
    /// </list>
    /// </summary>
    private bool IsFocusOnInteractiveControl(VirtualKey key)
    {
        if (XamlRoot is null) return false;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var focusState = (focused as Control)?.FocusState ?? FocusState.Unfocused;
        bool byKeyboard = focusState == FocusState.Keyboard;
        bool isActivationKey = key is VirtualKey.Space or VirtualKey.Enter;
        bool isNavigationKey = key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up
            or VirtualKey.Down or VirtualKey.Home or VirtualKey.End
            or VirtualKey.PageUp or VirtualKey.PageDown;

        DependencyObject? node = focused;
        while (node is not null)
        {
            switch (node)
            {
                case TextBox:
                case PasswordBox:
                case RichEditBox:
                case AutoSuggestBox:
                case NumberBox:
                case FlyoutPresenter:
                case MenuFlyoutPresenter:
                    return true;
                case ComboBox combo:
                    if (combo.IsDropDownOpen || (byKeyboard && isActivationKey)) return true;
                    break;
                case Slider:
                    if (byKeyboard && isNavigationKey) return true;
                    break;
                case ListViewBase:
                    if (key == VirtualKey.Delete) return true;
                    if (byKeyboard && (isNavigationKey || isActivationKey)) return true;
                    break;
                case Microsoft.UI.Xaml.Controls.Primitives.ButtonBase:
                case ToggleSwitch:
                    if (byKeyboard && isActivationKey) return true;
                    break;
            }
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    // --- Export flyout ---

    private void ExportFlyout_Opened(object? sender, object e)
    {
        if (ExportVM.IsExporting)
        {
            ShowExportingState();
            return;
        }

        if (ExportVM.ExportSucceeded)
        {
            ShowExportedState();
            return;
        }

        if (ExportVM.ExportFailed)
        {
            ShowErrorState();
            return;
        }

        // Show the format options first. The export used to start the moment the
        // flyout opened, which is why GIF — fully supported by ExportEngine — was
        // unreachable: there was no point at which a format could be chosen.
        ExportVM.PrepareForExport();
        SyncExportOptionsToViewModel();
        ShowExportOptionsState();
    }

    /// <summary>
    /// Pushes the view model's current format onto the option controls. Defaults live
    /// here rather than in XAML: an IsChecked set in markup fires Checked during
    /// InitializeComponent, before the suppress flag and x:Name fields exist.
    /// </summary>
    private void SyncExportOptionsToViewModel()
    {
        if (ExportFormatMp4Radio is null || ExportFormatGifRadio is null) return;

        _suppressExportFormatSync = true;
        try
        {
            ExportFormatMp4Radio.IsChecked = ExportVM.SelectedFormat == VideoFormat.MP4;
            ExportFormatGifRadio.IsChecked = ExportVM.SelectedFormat == VideoFormat.GIF;
        }
        finally
        {
            _suppressExportFormatSync = false;
        }

        UpdateExportFormatHint();
    }

    private void ExportFormat_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressExportFormatSync) return;
        if (ExportFormatGifRadio is null) return;

        ExportVM.SelectedFormat = ExportFormatGifRadio.IsChecked == true
            ? VideoFormat.GIF
            : VideoFormat.MP4;

        UpdateExportFormatHint();
    }

    private void UpdateExportFormatHint()
    {
        if (ExportGifHintText is null) return;

        ExportVM.RefreshGifEstimate();
        ExportGifHintText.Visibility = ExportVM.SelectedFormat == VideoFormat.GIF
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async void StartExport_Click(object sender, RoutedEventArgs e)
    {
        if (ExportVM.IsExporting) return;

        // Pause preview playback before export. The export pipeline composites
        // frames on the shared Win2D device; running it concurrently with the
        // preview's per-frame composition can corrupt output frames and crash
        // the encoder when both pull from the same source files at once.
        Preview.Pause();
        try { _audioPlayer?.Pause(); } catch { /* best-effort */ }
        try { _insertedAudioPlayer?.Pause(); } catch { /* best-effort */ }
        try { _stretchedAudioPlayer?.Pause(); } catch { /* best-effort */ }

        if (!ExportVM.ExportCommand.CanExecute(null))
        {
            ExportFlyout.Hide();
            EditorInfoBar.Message = "No recording available to export.";
            EditorInfoBar.Severity = InfoBarSeverity.Warning;
            EditorInfoBar.IsOpen = true;
            return;
        }

        ShowExportingState();
        await ExportVM.ExportCommand.ExecuteAsync(null);
    }

    private void ExportFlyout_Closed(object? sender, object e)
    {
        // Reset terminal state (Exported / Failed) so the next open starts a fresh
        // export. Without this, dismissing the flyout via click-outside leaves
        // ExportSucceeded=true; reopening the flyout would then short-circuit and
        // show the prior result instead of running a new export — which makes
        // subsequent style/edit changes appear to never apply to the output file.
        if (ExportVM.IsExporting) return;
        if (!ExportVM.ExportSucceeded && !ExportVM.ExportFailed) return;
        ExportVM.PrepareForExport();
        ShowExportOptionsState();
    }

    private void ExportVM_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExportViewModel.IsExporting) && ExportVM.IsExporting)
        {
            _styleDebouncer?.Flush();
            _cursorDebouncer?.Flush();
            _slideTextWindowDebouncer?.Flush();
        }

        if (e.PropertyName == nameof(ExportViewModel.IsExporting) && !ExportVM.IsExporting)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (ExportVM.ExportSucceeded)
                    ShowExportedState();
                else if (ExportVM.ExportFailed)
                    ShowErrorState();
                else if (ExportingPanel.Visibility == Visibility.Visible)
                {
                    // Cancelled. Only dismiss if the flyout is still showing the export
                    // that was cancelled — the user may already have reopened it, and a
                    // blind Hide() would then close the fresh options panel under them.
                    ExportFlyout.Hide();
                }
            });
        }
    }

    private void ShowExportOptionsState()
    {
        ExportOptionsPanel.Visibility = Visibility.Visible;
        ExportingPanel.Visibility = Visibility.Collapsed;
        ExportedPanel.Visibility = Visibility.Collapsed;
        ExportErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowExportingState()
    {
        ExportOptionsPanel.Visibility = Visibility.Collapsed;
        ExportingPanel.Visibility = Visibility.Visible;
        ExportedPanel.Visibility = Visibility.Collapsed;
        ExportErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowExportedState()
    {
        ExportOptionsPanel.Visibility = Visibility.Collapsed;
        ExportingPanel.Visibility = Visibility.Collapsed;
        ExportedPanel.Visibility = Visibility.Visible;
        ExportErrorPanel.Visibility = Visibility.Collapsed;
        ExportWarningTextBlock.Visibility = string.IsNullOrEmpty(ExportVM.ExportWarningText)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void ShowErrorState()
    {
        ExportOptionsPanel.Visibility = Visibility.Collapsed;
        ExportingPanel.Visibility = Visibility.Collapsed;
        ExportedPanel.Visibility = Visibility.Collapsed;
        ExportErrorPanel.Visibility = Visibility.Visible;
    }

    private void OpenFileLocation_Click(object sender, RoutedEventArgs e)
    {
        ExportVM.OpenOutputFolderCommand.Execute(null);
    }

    private void CancelExport_Click(object sender, RoutedEventArgs e)
    {
        ExportVM.CancelExportCommand.Execute(null);
    }

    private void CloseFlyout_Click(object sender, RoutedEventArgs e)
    {
        ExportFlyout.Hide();
        // Reset state so next open starts a fresh export
        ExportVM.PrepareForExport();
        ShowExportOptionsState();
    }

    private void AddTextSlide_Click(object sender, RoutedEventArgs e)
    {
        var slide = new TextSlideSegment
        {
            Text = "Title",
            Duration = TimeSpan.FromSeconds(3),
            Animation = TextSlideAnimation.WordReveal,
        };

        var playhead = ViewModel.Model.PlayheadPosition;

        var operation = new InsertSegmentOnOverlayTrackOperation(slide, playhead);
        ViewModel.UndoRedoManager.Execute(operation);

        // Select the new slide and show properties
        _selectedTextSlideId = slide.Id;
        Timeline.SelectSegment(slide.Id);
        ShowTextSlidePanel(slide);

        InvalidatePreview();
    }

    /// <summary>
    /// Creates a new text overlay at the playhead's current source time (mapping through
    /// the same output→source logic the live preview uses) and selects it so its pane opens
    /// immediately. A no-op when the playhead can't be mapped to any source (no primary
    /// video loaded yet).
    /// </summary>
    private void AddTextOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (GetPlayheadSourceTimeForOverlay() is not { } mapped) return;

        var operation = new AddTextOverlayOperation(
            mapped.SourceTime, TextOverlayDefaultDuration, sourceVideoFilePath: mapped.VideoFilePath);
        ViewModel.UndoRedoManager.Execute(operation);

        Timeline.SelectedTextOverlayId = operation.CreatedId;
        _selectedTextOverlayId = operation.CreatedId;
        SyncTextOverlayUI(operation.CreatedId);
        Timeline.InvalidateAllCanvases();

        // The overlay starts at the playhead, and every animation is fully transparent on
        // its very first frame - so the thing the user just inserted would render as
        // nothing at all until they scrubbed into it, which reads as "insert is broken".
        // Park the playhead past the entrance so the new overlay is visible, selected and
        // directly editable on the preview the moment it appears.
        SeekPastOverlayEntrance(TextOverlayDefaultDuration);

        RefreshOverlayPreview();
    }

    /// <summary>Duration a newly inserted text overlay is created with.</summary>
    private static readonly TimeSpan TextOverlayDefaultDuration = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Moves the playhead from a new overlay's start to its middle, which is past the
    /// entrance animation and before the exit, so the overlay renders at full opacity.
    /// <paramref name="sourceDuration"/> is the overlay's source-time length; the offset is
    /// applied in output time, because a sped-up segment covers that source range in
    /// proportionally less output time.
    /// </summary>
    private void SeekPastOverlayEntrance(TimeSpan sourceDuration)
    {
        var model = ViewModel.Model;
        double speed = 1.0;
        VideoSegment? owning = null;

        if (model.Segments.Count > 0 &&
            model.GetSegmentAtTime(Timeline.PlayheadPosition).Segment is VideoSegment seg)
        {
            owning = seg;
            if (seg.SpeedFactor > 0) speed = seg.SpeedFactor;
        }

        var offset = TimeSpan.FromTicks((long)(sourceDuration.Ticks / 2 / speed));
        var target = Timeline.PlayheadPosition + offset;

        // Stay inside the clip the overlay belongs to. The overlay is only active over its
        // own recording, so a midpoint that spills past the clip boundary would land on the
        // next segment (another recording, or a text slide) where it renders nothing at all
        // — the very problem this seek exists to avoid. Back off just inside the end so the
        // playhead is still within the clip rather than exactly on its exclusive edge.
        if (owning is not null && target >= owning.End)
            target = owning.End - TimeSpan.FromMilliseconds(1);

        // Never run past the end of the timeline; the overlay is still partly visible
        // wherever we land, and seeking beyond the content would blank the preview.
        var end = model.TotalSegmentsDuration;
        if (end > TimeSpan.Zero && target > end)
            target = end;
        if (target < Timeline.PlayheadPosition) target = Timeline.PlayheadPosition;
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;

        Preview.Pause();
        Timeline.PlayheadPosition = target;
        Preview.PlayheadPosition = target;
        model.PlayheadPosition = target;
        _ = UpdatePreviewFrameAsync(target, force: true);
    }

    /// <summary>
    /// Maps the playhead's output-time position to the source time (and owning recording)
    /// a newly-created text overlay should be authored against, mirroring the output→source
    /// mapping the live preview renders with. Returns null when there is nothing to author
    /// the overlay against (no primary video, or the playhead sits over a non-video segment
    /// such as a text slide).
    /// </summary>
    private (string? VideoFilePath, TimeSpan SourceTime)? GetPlayheadSourceTimeForOverlay()
    {
        var model = ViewModel.Model;
        var position = Timeline.PlayheadPosition;

        if (model.Segments.Count > 0)
        {
            var (segment, localOffset) = model.GetSegmentAtTime(position);
            if (segment is not VideoSegment videoSeg) return null;

            var sourceInSeg = videoSeg.SourceStart +
                TimeSpan.FromTicks((long)(localOffset.Ticks * videoSeg.SpeedFactor));

            // null SourceVideoFilePath means "the primary recording" (mirrors
            // ZoomKeyframe/TextOverlaySegment's convention), so map the primary video's own
            // segments to null rather than storing its path explicitly.
            bool isPrimary = string.Equals(videoSeg.VideoFilePath, PrimaryVideoPath, StringComparison.OrdinalIgnoreCase);
            return (isPrimary ? null : videoSeg.VideoFilePath, sourceInSeg);
        }

        // Legacy (pre-segment) projects: the whole timeline is the primary recording.
        if (string.IsNullOrEmpty(PrimaryVideoPath)) return null;
        return (null, MapToSourceTime(position));
    }

    private void RecordMore_Click(object sender, RoutedEventArgs e)
    {
        // Navigate to RecordingPage in append mode
        Preview?.Pause();
        _audioPlayer?.Stop();
        _insertedAudioPlayer?.Stop();
        _stretchedAudioPlayer?.Stop();
        Frame.Navigate(typeof(RecordingPage), "append");
    }

    /// <summary>
    /// Lets the user pick an external video file and inserts it into the project. The file is
    /// normalised by <see cref="VideoImportService"/> (transcoded to a constant-frame-rate
    /// H.264 clip, its audio extracted to WAV) so the rest of the editor can treat it exactly
    /// like an appended recording — the only difference being that it carries no cursor, click
    /// or keystroke data.
    /// </summary>
    private async void ImportVideo_Click(object sender, RoutedEventArgs e)
    {
        // async void: anything escaping here goes straight to the XAML dispatcher.
        try
        {
            if (RejectWhileExporting("import a video")) return;

            Windows.Storage.StorageFile? file = null;
            try
            {
                file = await PickerHelper.PickSingleFileAsync(
                    Windows.Storage.Pickers.PickerLocationId.VideosLibrary,
                    VideoImportService.SupportedExtensions,
                    Windows.Storage.Pickers.PickerViewMode.Thumbnail);
            }
            catch (Exception ex)
            {
                Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Import picker failed: {ex.Message}");
            }
            if (file is null || _pageUnloaded) return;

            // Captured before the transcode: the playhead can move while a multi-second import
            // runs, and the imported clip belongs where the user was when they asked for it.
            var insertAt = Timeline?.PlayheadPosition ?? ViewModel.Model.PlayheadPosition;

            await ImportVideoFileAsync(file.Path, insertAt);
        }
        catch (Exception ex)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Import video FAILED: {ex}");
            ShowEditorMessage($"Could not import video: {ex.Message}", InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// Normalises one video file and inserts it at <paramref name="insertAt"/>. Shared by the
    /// Insert menu, the empty-state button and file drop, so every route in gets the same
    /// progress, cancellation and error reporting rather than three near-copies of it.
    /// Returns the inserted segment, or <c>null</c> when the import failed or was cancelled.
    /// </summary>
    private async Task<VideoSegment?> ImportVideoFileAsync(string path, TimeSpan insertAt)
    {
        if (RejectWhileExporting("import a video")) return null;

        // Import transcodes the whole file, so it can run for many seconds; surface progress
        // and a cancel path rather than freezing the UI on a silent await.
        using var cts = new CancellationTokenSource();
        var (dialog, bar) = DialogHelper.BuildProgressDialog(
            XamlRoot, "Importing video", "Transcoding and importing the video…", cts);
        var progress = new Progress<double>(p =>
        {
            // Progress arrives on a background thread; marshal the bound update onto the UI.
            DispatcherQueue.TryEnqueue(() => bar.Value = Math.Clamp(p, 0, 1) * 100);
        });

        Windows.Foundation.IAsyncOperation<ContentDialogResult> showTask;
        try
        {
            showTask = dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            // WinUI refuses a second ContentDialog; do not run an import the user cannot cancel.
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Video import progress dialog failed: {ex.Message}");
            ShowEditorMessage("Could not import video: another dialog is open.", InfoBarSeverity.Error);
            return null;
        }
        string? errorMessage = null;
        VideoSegment? insertedSegment = null;
        try
        {
            var result = await VideoImportService.ImportAsync(path, null, progress, cts.Token);

            // The import staying on this page means the editor must be told to reload; the
            // service fires ProjectChanged, which the EditorViewModel turns into a
            // ModelReloaded the page already handles (timeline swap + preview re-init).
            var inserted = ProjectService.Instance.ImportVideo(result, insertAt);
            if (inserted is not null)
            {
                insertedSegment = inserted;
                _selectedPrimarySegmentId = inserted.Id;
                _selectedTextSlideId = null;
                Timeline?.SelectSegment(inserted.Id);
                HideTextSlidePanel();
                InvalidatePreview();
            }

            // The source had an audio track but it could not be extracted: say so instead of
            // leaving the user with a silently mute clip.
            if (result.AudioWarning is { Length: > 0 } audioWarning)
                ShowEditorMessage(audioWarning, InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException)
        {
            // User cancelled — nothing to report.
        }
        catch (VideoImportException ex)
        {
            errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Video import failed: {ex}");
            errorMessage = ex.Message;
        }
        finally
        {
            // Fully close the progress dialog before anything else opens one: only a single
            // ContentDialog may be shown at a time, so the error dialog below must wait for it.
            dialog.Hide();
            try { await showTask; } catch { /* dialog dismissed */ }
        }

        if (errorMessage is not null)
            await ShowProjectDialogAsync("Could not import video", errorMessage);

        return insertedSegment;
    }

    /// <summary>Inserts an external audio file as narration at the playhead.</summary>
    private void ImportVoiceOver_Click(object sender, RoutedEventArgs e)
        => _ = ImportAudioAsync(AudioTrackKind.VoiceOver);

    /// <summary>Inserts an external audio file as a background music bed at the playhead.</summary>
    private void ImportMusic_Click(object sender, RoutedEventArgs e)
        => _ = ImportAudioAsync(AudioTrackKind.Music);

    /// <summary>
    /// Lets the user pick an external audio file and inserts it at the playhead as an
    /// <see cref="AudioTrack"/>. The file is normalised by <see cref="AudioImportService"/>
    /// into a PCM WAV, so preview (which seeks by byte offset) and export (which trims by
    /// time) both land on the same sample.
    /// </summary>
    /// <remarks>
    /// Anchored to the playhead, and to the OUTPUT timeline, deliberately: a voice-over
    /// belongs to the moment in the finished video the user is looking at, and must stay
    /// there when the footage beneath it is later trimmed or reordered — which is exactly
    /// what separates an inserted track from the recording's own audio.
    /// </remarks>
    private async Task ImportAudioAsync(AudioTrackKind kind)
    {
        bool isMusic = kind == AudioTrackKind.Music;
        string label = isMusic ? "music" : "voice over";
        if (RejectWhileExporting($"insert {label}")) return;

        // An audio track has no frames, so unlike a video import it cannot start a project.
        // Checked BEFORE the picker so the user is not made to choose a file first.
        if (ProjectService.Instance.CurrentProject is null)
        {
            await ShowProjectDialogAsync(
                $"Could not insert {label}",
                "Open or record a project first — audio is inserted into an existing timeline.");
            return;
        }

        Windows.Storage.StorageFile? file = null;
        try
        {
            file = await PickerHelper.PickSingleFileAsync(
                Windows.Storage.Pickers.PickerLocationId.MusicLibrary,
                AudioImportService.SupportedExtensions,
                Windows.Storage.Pickers.PickerViewMode.List);
        }
        catch (Exception ex)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Audio import picker failed: {ex.Message}");
        }
        if (file is null) return;

        // Captured before the transcode: the playhead can move while a multi-second import
        // runs, and the track belongs where the user was when they asked for it.
        var startTime = Timeline?.PlayheadPosition ?? ViewModel.Model.PlayheadPosition;

        await ImportAudioFileAsync(file.Path, kind, startTime);
    }

    /// <summary>
    /// Normalises one audio file and inserts it as an <see cref="AudioTrack"/> starting at
    /// <paramref name="startTime"/>. Shared by the Insert menu and file drop.
    /// </summary>
    private async Task ImportAudioFileAsync(string path, AudioTrackKind kind, TimeSpan startTime)
    {
        bool isMusic = kind == AudioTrackKind.Music;
        string label = isMusic ? "music" : "voice over";
        if (RejectWhileExporting($"insert {label}")) return;

        using var cts = new CancellationTokenSource();
        var (dialog, bar) = DialogHelper.BuildProgressDialog(
            XamlRoot, $"Importing {label}", "Converting and importing the audio…", cts);
        var progress = new Progress<double>(p =>
        {
            DispatcherQueue.TryEnqueue(() => bar.Value = Math.Clamp(p, 0, 1) * 100);
        });

        Windows.Foundation.IAsyncOperation<ContentDialogResult> showTask;
        try
        {
            showTask = dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Audio import progress dialog failed: {ex.Message}");
            ShowEditorMessage($"Could not insert {label}: another dialog is open.", InfoBarSeverity.Error);
            return;
        }
        string? errorMessage = null;
        try
        {
            var result = await AudioImportService.ImportAsync(path, null, progress, cts.Token);

            // Executed through the undo manager, like every other timeline edit: an inserted
            // track lives on TimelineModel.AudioTracks precisely so Ctrl+Z can take it back.
            var name = Path.GetFileNameWithoutExtension(result.SourceFileName);

            // Clamped to what is left of the timeline. A music bed is routinely far longer
            // than the footage, and a block running past the end of the ruler puts its own
            // trim handle somewhere the user cannot reach or scroll to. The rest of the file
            // is not lost — the lane draws it dimmed behind the block, so it can be dragged
            // back in from the right edge whenever there is room for it.
            var timelineEnd = ViewModel.Model.DisplayDuration;
            var start = startTime < TimeSpan.Zero ? TimeSpan.Zero : startTime;

            // A playhead parked AT the end of the timeline (pressing End, or a clip that ends
            // the project) leaves no room at all, and a block starting there maps to the
            // canvas's right edge — so it draws as nothing, and the ruler cannot scroll past
            // DisplayDuration to reach it. The insert would appear to do nothing at all. Back
            // the start off just far enough for the clip to land somewhere it can be seen and
            // grabbed; the audio is still anchored as late as it can be.
            if (timelineEnd > TimeSpan.Zero && start >= timelineEnd)
            {
                var wanted = result.Duration < timelineEnd ? result.Duration : timelineEnd;
                start = timelineEnd - wanted;
            }

            TimeSpan? duration = null;
            if (timelineEnd > start)
            {
                var room = timelineEnd - start;
                if (room < result.Duration)
                {
                    // Never clamp below the minimum a block can be trimmed to, or inserting
                    // at the very end of the timeline would produce something too small to
                    // grab and drag back out.
                    duration = room >= AudioTrackEditing.MinDuration
                        ? room
                        : AudioTrackEditing.MinDuration;
                }
            }

            var operation = new AddAudioTrackOperation(new AudioTrack
            {
                FilePath = result.AudioFilePath,
                Name = string.IsNullOrWhiteSpace(name) ? (isMusic ? "Music" : "Voice over") : name,
                Kind = kind,
                StartTime = start,
                TrimStart = TimeSpan.Zero,
                SourceDuration = result.Duration,
                Duration = duration,
                Volume = AudioTrack.DefaultVolumeFor(kind),
            });

            ViewModel.UndoRedoManager.Execute(operation);

            // The import can run for many seconds, during which the page may have been
            // unloaded — the model edit above still stands (it is the shared timeline), but
            // there may no longer be a control to select in or a preview to rebuild.
            if (Timeline is not null)
            {
                Timeline.SelectedInsertedAudioTrackId = operation.CreatedId;
                RefreshInsertedAudio();
            }
        }
        catch (OperationCanceledException)
        {
            // User cancelled — nothing to report.
        }
        catch (AudioImportException ex)
        {
            errorMessage = ex.Message;
        }
        catch (Exception ex)
        {
            Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"Audio import failed: {ex}");
            errorMessage = ex.Message;
        }
        finally
        {
            // Only one ContentDialog may be shown at a time, so the error dialog below has
            // to wait for this one to finish closing.
            dialog.Hide();
            try { await showTask; } catch { /* dialog dismissed */ }
        }

        if (errorMessage is not null)
            await ShowProjectDialogAsync($"Could not insert {label}", errorMessage);
    }
}
