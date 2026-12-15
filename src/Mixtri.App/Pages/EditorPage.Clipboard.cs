using Microsoft.UI.Xaml.Controls;
using Mixtri.Core.Models;
using Mixtri.Core.Timeline;

namespace Mixtri_App.Pages;

/// <summary>
/// Timeline clipboard: copy / cut / paste / duplicate for every kind of timeline item that
/// can stand on its own — video clips, text slides, text overlays, camera moves, zoom
/// segments and inserted voice-over/music blocks.
/// </summary>
/// <remarks>
/// <para>Paste is an INSERT at the playhead (Final Cut style): a base-track clip or slide
/// splits whatever is under the playhead and ripples the rest right; an overlay-track item
/// lands on the first free overlay lane; source-anchored items (text overlays, zooms, camera
/// moves) land at the playhead's source time on the clip under it; audio lands at the
/// playhead. Duplicate places the copy directly after the original. Every paste is one
/// undoable operation and copies every property of the original (speed, style, audio
/// mode, frame style, ...).</para>
/// <para>Not copyable, by design: cursor anchors and click markers are corrections to the
/// recording's own telemetry rather than free-standing items, and transitions belong to a
/// boundary (use Apply to all instead). A video clip's zooms, text overlays and camera moves
/// are anchored to source time on its FIRST occurrence, so they are copied separately rather
/// than doubled onto a pasted clip.</para>
/// </remarks>
public sealed partial class EditorPage
{
    /// <summary>A detached copy of the last copied item (segment, zoom keyframe or audio track).</summary>
    private object? _timelineClipboard;

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// What is selected, resolved in the same order DeleteSelection uses so Copy, Cut and
    /// Delete always act on the same item.
    /// </summary>
    private object? SelectedClipboardItem()
    {
        var model = ViewModel.Model;
        if (Timeline.SelectedInsertedAudioTrackId is { } audioId)
            return model.AudioTracks.FirstOrDefault(t => t.Id == audioId);
        if (Timeline.SelectedCameraSegmentId is { } cameraId)
            return model.CameraSegments.FirstOrDefault(c => c.Id == cameraId);
        if (SelectedTextOverlay() is { } overlay)
            return overlay;
        if (Timeline.SelectedZoomKeyframeId is { } zoomId)
            return model.ZoomKeyframes.FirstOrDefault(k => k.Id == zoomId);
        var segmentId = Timeline.SelectedSegmentId ?? _selectedPrimarySegmentId;
        return segmentId is null ? null : model.Segments.FirstOrDefault(s => s.Id == segmentId);
    }

    private static object Detach(object item) => item switch
    {
        AudioTrack track => track.Clone(),
        // Paste and Duplicate promote the copy to IsManual, and a zoom with no explicit
        // framing mode (HasAuthoredCenter == null) takes its mode from IsManual. Pin the
        // original's effective mode here, or a click zoom that follows the cursor would come
        // back frozen at its original click position.
        ZoomKeyframe keyframe => keyframe with { HasAuthoredCenter = keyframe.UsesAuthoredCenter },
        TimelineSegment segment => segment with { },
        _ => item,
    };

    private static string DescribeClipboardItem(object item) => item switch
    {
        VideoSegment => "clip",
        TextSlideSegment => "text slide",
        TextOverlaySegment => "text overlay",
        CameraSegment => "camera move",
        ZoomKeyframe => "zoom",
        AudioTrack => "audio block",
        _ => "item",
    };

    internal void CopySelection()
    {
        if (SelectedClipboardItem() is not { } item)
        {
            ShowEditorMessage("Select a clip, slide, overlay, zoom, camera move or audio block to copy it.",
                InfoBarSeverity.Informational);
            return;
        }
        _timelineClipboard = Detach(item);
        Timeline.CanPaste = true;
        Mixtri.Core.Diagnostics.DiagLog.Write("Editor", $"copied {DescribeClipboardItem(item)}");
    }

    /// <summary>
    /// True when Delete would act on a cursor point or a click marker. Those are corrections
    /// to the recording's own telemetry and cannot be copied, so Cut must leave them alone
    /// rather than delete one while the clipboard still holds something unrelated.
    /// Mirrors the order <c>DeleteSelection</c> resolves its target in.
    /// </summary>
    private bool DeleteTargetIsUncopyable() =>
        Timeline.SelectedInsertedAudioTrackId is null &&
        Timeline.SelectedCameraSegmentId is null &&
        Timeline.SelectedTextOverlayId is null &&
        (Timeline.SelectedCursorAnchorId is not null || Timeline.SelectedClickTicks is not null);

    internal void PasteAtPlayhead()
    {
        if (_timelineClipboard is not { } item)
        {
            ShowEditorMessage("Nothing to paste yet — copy an item first (Ctrl+C).", InfoBarSeverity.Informational);
            return;
        }
        InsertCopy(Detach(item), atPlayhead: true, original: null);
    }

    internal void DuplicateSelection()
    {
        if (SelectedClipboardItem() is not { } item)
        {
            ShowEditorMessage("Select an item on the timeline to duplicate it.", InfoBarSeverity.Informational);
            return;
        }
        InsertCopy(Detach(item), atPlayhead: false, original: item);
    }

    /// <summary>
    /// Inserts <paramref name="copy"/> (already detached) either at the playhead or directly
    /// after <paramref name="original"/>, with a fresh identity.
    /// </summary>
    private void InsertCopy(object copy, bool atPlayhead, object? original)
    {
        var model = ViewModel.Model;
        var playhead = Timeline.PlayheadPosition;

        // After the last clip is deleted (including a Cut of it) the project is closed. Pasting
        // into that empty editor would create content no project owns — unsaveable, not
        // exportable and invisible to the unsaved-work guards — so refuse it there.
        if (Mixtri_App.Services.ProjectService.Instance.CurrentProject is null)
        {
            ShowEditorMessage("Open or record a project before pasting.", InfoBarSeverity.Informational);
            return;
        }

        switch (copy)
        {
            case VideoSegment or TextSlideSegment:
            {
                var segment = (TimelineSegment)copy;
                var placed = segment with { Id = NewId(), InTransition = null };
                bool overlayLane = segment.TrackIndex > TimelineModel.BaseTrackIndex;
                var at = atPlayhead ? playhead : ((TimelineSegment)original!).End;

                IEditOperation op = overlayLane
                    ? new InsertSegmentOnOverlayTrackOperation(placed, at, atPlayhead ? -1 : segment.TrackIndex)
                    : new SplitAndInsertSegmentOperation(at, placed,
                        placed is VideoSegment ? "Paste Clip" : "Paste Text Slide");
                ViewModel.UndoRedoManager.Execute(op);

                Timeline.SelectSegment(placed.Id);
                if (placed is TextSlideSegment slide)
                {
                    _selectedTextSlideId = slide.Id;
                    ShowTextSlidePanel(slide);
                }
                else
                {
                    _selectedTextSlideId = null;
                    OnSegmentSelected(this, placed.Id);
                }
                Timeline.Refresh();
                InvalidatePreview();
                break;
            }

            case TextOverlaySegment overlay:
            {
                TextOverlaySegment placed;
                if (atPlayhead)
                {
                    if (GetPlayheadSourceTimeForOverlay() is not { } mapped)
                    {
                        ShowEditorMessage("Move the playhead over a video clip to paste a text overlay.", InfoBarSeverity.Informational);
                        return;
                    }
                    placed = overlay with { Id = NewId(), Start = mapped.SourceTime, SourceVideoFilePath = mapped.VideoFilePath };
                }
                else
                {
                    placed = overlay with { Id = NewId(), Start = overlay.End };
                }

                var op = new AddTextOverlayOperation(placed);
                ViewModel.UndoRedoManager.Execute(op);
                Timeline.SelectedTextOverlayId = op.CreatedId;
                _selectedTextOverlayId = op.CreatedId;
                SyncTextOverlayUI(op.CreatedId);
                Timeline.InvalidateAllCanvases();
                RefreshOverlayPreview();
                break;
            }

            case CameraSegment camera:
            {
                CameraSegment placed;
                if (atPlayhead)
                {
                    // Camera moves are authored on the primary recording's webcam timeline.
                    if (GetPlayheadSourceTimeForOverlay() is not { VideoFilePath: null } mapped)
                    {
                        ShowEditorMessage("Camera moves can only be pasted over the original recording.", InfoBarSeverity.Informational);
                        return;
                    }
                    placed = camera with { Id = NewId(), Start = mapped.SourceTime };
                }
                else
                {
                    placed = camera with { Id = NewId(), Start = camera.End };
                }

                var op = new AddCameraSegmentOperation(placed);
                ViewModel.UndoRedoManager.Execute(op);
                Timeline.SelectedCameraSegmentId = op.CreatedId;
                _selectedCameraSegmentId = op.CreatedId;
                SyncCameraSegmentUI(op.CreatedId);
                Timeline.InvalidateAllCanvases();
                InvalidatePreview();
                break;
            }

            case ZoomKeyframe keyframe:
            {
                ZoomKeyframe placed;
                if (atPlayhead)
                {
                    if (model.GetSegmentAtTime(playhead).Segment is not VideoSegment owner ||
                        GetPlayheadSourceTimeForOverlay() is not { } mapped)
                    {
                        ShowEditorMessage("Move the playhead over a video clip to paste a zoom.", InfoBarSeverity.Informational);
                        return;
                    }
                    // The zoom STARTS at the playhead (its anticipation ramp included).
                    placed = keyframe with
                    {
                        Id = NewId(),
                        Timestamp = mapped.SourceTime + keyframe.PreDuration,
                        SourceVideoFilePath = mapped.VideoFilePath,
                        OwningSegmentId = owner.Id,
                        IsManual = true,
                    };
                }
                else
                {
                    placed = keyframe with
                    {
                        Id = NewId(),
                        Timestamp = keyframe.End + keyframe.PreDuration,
                        IsManual = true,
                    };
                }

                var op = new AddZoomSegmentOperation(placed);
                ViewModel.UndoRedoManager.Execute(op);
                Timeline.SelectedZoomKeyframeId = op.CreatedId;
                OnZoomSegmentSelected(this, op.CreatedId);
                Timeline.InvalidateAllCanvases();
                InvalidatePreview();
                break;
            }

            case AudioTrack track:
            {
                var placed = track.Clone();
                placed.Id = NewId();
                // A pasted block is ordinary inserted audio: tying it to the clip the original
                // was detached from would make re-attaching that clip delete the copy too.
                placed.DetachedFromSegmentId = null;
                placed.StartTime = atPlayhead ? playhead : track.End;

                ViewModel.UndoRedoManager.Execute(new AddAudioTrackOperation(placed));

                // Select the new block, as every other branch selects what it placed: a second
                // Duplicate then continues after this copy instead of stacking onto it, and
                // Delete removes the copy rather than the original. Clearing first matters —
                // the audio selection setter does not clear the other selection kinds.
                Timeline.SelectSegment(null);
                // The control raises its deselection event only for a segment it held, so drop
                // the page's own fallback mirror too (it also collapses the slide/clip panels).
                if (_selectedPrimarySegmentId is not null || _selectedTextSlideId is not null)
                    OnSegmentSelected(this, null);
                Timeline.SelectedInsertedAudioTrackId = placed.Id;

                RefreshInsertedAudio();
                Timeline.Refresh();
                break;
            }
        }
    }
}
