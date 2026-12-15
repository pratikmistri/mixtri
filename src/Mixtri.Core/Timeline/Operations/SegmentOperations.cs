namespace Mixtri.Core.Timeline;

// ─── Segment-based edit operations ───────────────────────────────────

public class AddTextSlideOperation : SegmentEditOperationBase
{
    private readonly int _insertIndex;
    private readonly TextSlideSegment _slide;

    public override string Description => "Add Text Slide";

    /// <param name="insertIndex">
    /// Index in <see cref="TimelineModel.Segments"/> to insert at.
    /// Use -1 to append at end.
    /// </param>
    public AddTextSlideOperation(TextSlideSegment slide, int insertIndex = -1)
    {
        _slide = slide ?? throw new ArgumentNullException(nameof(slide));
        _insertIndex = insertIndex;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        int idx = _insertIndex < 0 || _insertIndex > model.Segments.Count
            ? model.Segments.Count
            : _insertIndex;
        model.Segments.Insert(idx, _slide);
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        model.Segments.Remove(_slide);
        return true;
    }
}

public class UpdateTextSlideOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly string _newText;
    private readonly string _newFontFamily;
    private readonly double _newFontSize;
    private readonly bool _newIsBold;
    private readonly bool _newIsItalic;
    private readonly string _newTextColor;
    private readonly string _newBackgroundColor;
    private readonly TimeSpan _newDuration;
    private readonly TextSlideAnimation _newAnimation;
    private readonly bool _updatesTextWindow;
    private readonly TimeSpan _newTextInStart;
    private readonly TimeSpan? _newTextInDuration;
    private readonly TimeSpan? _newTextOutEnd;
    private readonly TimeSpan? _newTextOutDuration;

    private string _oldText = "";
    private string _oldFontFamily = "";
    private double _oldFontSize;
    private bool _oldIsBold;
    private bool _oldIsItalic;
    private string _oldTextColor = "";
    private string _oldBackgroundColor = "";
    private TimeSpan _oldDuration;
    private TextSlideAnimation _oldAnimation;
    private TimeSpan _oldTextInStart;
    private TimeSpan? _oldTextInDuration;
    private TimeSpan? _oldTextOutEnd;
    private TimeSpan? _oldTextOutDuration;

    public override string Description => "Update Text Slide";

    public UpdateTextSlideOperation(
        string segmentId,
        string text, string fontFamily, double fontSize,
        bool isBold, bool isItalic,
        string textColor, string backgroundColor,
        TimeSpan duration, TextSlideAnimation animation)
        : this(segmentId, text, fontFamily, fontSize, isBold, isItalic, textColor, backgroundColor,
            duration, animation, default, null, null, null, false)
    {
    }

    public UpdateTextSlideOperation(
        string segmentId,
        string text, string fontFamily, double fontSize,
        bool isBold, bool isItalic,
        string textColor, string backgroundColor,
        TimeSpan duration, TextSlideAnimation animation,
        TimeSpan textInStart, TimeSpan? textInDuration,
        TimeSpan? textOutEnd, TimeSpan? textOutDuration)
        : this(segmentId, text, fontFamily, fontSize, isBold, isItalic, textColor, backgroundColor,
            duration, animation, textInStart, textInDuration, textOutEnd, textOutDuration, true)
    {
    }

    private UpdateTextSlideOperation(
        string segmentId,
        string text, string fontFamily, double fontSize,
        bool isBold, bool isItalic,
        string textColor, string backgroundColor,
        TimeSpan duration, TextSlideAnimation animation,
        TimeSpan textInStart, TimeSpan? textInDuration,
        TimeSpan? textOutEnd, TimeSpan? textOutDuration,
        bool updatesTextWindow)
    {
        _segmentId = segmentId;
        _newText = text;
        _newFontFamily = fontFamily;
        _newFontSize = fontSize;
        _newIsBold = isBold;
        _newIsItalic = isItalic;
        _newTextColor = textColor;
        _newBackgroundColor = backgroundColor;
        _newDuration = duration;
        _newAnimation = animation;
        _newTextInStart = textInStart;
        _newTextInDuration = textInDuration;
        _newTextOutEnd = textOutEnd;
        _newTextOutDuration = textOutDuration;
        _updatesTextWindow = updatesTextWindow;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        var slide = model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == _segmentId);
        if (slide is null) return NothingToDo();

        _oldText = slide.Text;
        _oldFontFamily = slide.FontFamily;
        _oldFontSize = slide.FontSize;
        _oldIsBold = slide.IsBold;
        _oldIsItalic = slide.IsItalic;
        _oldTextColor = slide.TextColor;
        _oldBackgroundColor = slide.BackgroundColor;
        _oldDuration = slide.Duration;
        _oldAnimation = slide.Animation;
        _oldTextInStart = slide.TextInStart;
        _oldTextInDuration = slide.TextInDuration;
        _oldTextOutEnd = slide.TextOutEnd;
        _oldTextOutDuration = slide.TextOutDuration;

        slide.Text = _newText;
        slide.FontFamily = _newFontFamily;
        slide.FontSize = _newFontSize;
        slide.IsBold = _newIsBold;
        slide.IsItalic = _newIsItalic;
        slide.TextColor = _newTextColor;
        slide.BackgroundColor = _newBackgroundColor;
        slide.Duration = _newDuration;
        slide.Animation = _newAnimation;
        if (_updatesTextWindow)
        {
            slide.TextInStart = _newTextInStart;
            slide.TextInDuration = _newTextInDuration;
            slide.TextOutEnd = _newTextOutEnd;
            slide.TextOutDuration = _newTextOutDuration;
        }

        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        var slide = model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == _segmentId);
        if (slide is null) return false;

        slide.Text = _oldText;
        slide.FontFamily = _oldFontFamily;
        slide.FontSize = _oldFontSize;
        slide.IsBold = _oldIsBold;
        slide.IsItalic = _oldIsItalic;
        slide.TextColor = _oldTextColor;
        slide.BackgroundColor = _oldBackgroundColor;
        slide.Duration = _oldDuration;
        slide.Animation = _oldAnimation;
        if (_updatesTextWindow)
        {
            slide.TextInStart = _oldTextInStart;
            slide.TextInDuration = _oldTextInDuration;
            slide.TextOutEnd = _oldTextOutEnd;
            slide.TextOutDuration = _oldTextOutDuration;
        }

        return true;
    }
}

public class RemoveSegmentOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private TimelineSegment? _removedSegment;
    private int _removedIndex;

    // Zoom keyframes the removal orphaned, with the index each held, so Undo puts the
    // whole edit back — not just the clip.
    private readonly List<(int Index, ZoomKeyframe Keyframe)> _orphanedKeyframes = [];

    public override string Description => "Remove Segment";

    public RemoveSegmentOperation(string segmentId)
    {
        _segmentId = segmentId;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        // Undo state belongs to THIS run: a no-op redo must not leave the previous run's
        // removed segment behind for UndoCore to re-insert at index -1.
        _removedSegment = null;
        _orphanedKeyframes.Clear();
        _removedIndex = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (_removedIndex < 0) return NothingToDo();
        _removedSegment = model.Segments[_removedIndex];
        model.Segments.RemoveAt(_removedIndex);

        // Redo re-enters here, so never accumulate across runs.
        _orphanedKeyframes.Clear();
        if (_removedSegment is VideoSegment removedVideo)
            RemoveOrphanedZoomKeyframes(model, removedVideo);

        return true;
    }

    /// <summary>
    /// Drops the zoom keyframes whose ONLY remaining home was the clip just deleted.
    /// </summary>
    /// <remarks>
    /// A keyframe is anchored to a source time, not to an output position, and the timeline
    /// resolves that through whichever kept segment shows the footage. Delete the last
    /// segment showing it and nothing does — but the keyframe survived in
    /// <see cref="TimelineModel.ZoomKeyframes"/>, so the zoom track fell back to another
    /// segment cut from the SAME recording and extrapolated a position outside that
    /// segment's range: a "ghost" zoom block sitting over unrelated footage (typically a
    /// text slide), selectable and editable but describing an edit no frame can show.
    /// <para>
    /// Scoped deliberately to keyframes the removed clip actually showed
    /// (<see cref="TimelineModel.ZoomKeyframeIntersects"/>) and that no OTHER kept segment
    /// still shows — so splitting or duplicating a recording, where a sibling piece still
    /// covers the same source range, changes nothing, and a keyframe orphaned by some
    /// earlier edit is not swept up by an unrelated delete.
    /// </para>
    /// </remarks>
    private void RemoveOrphanedZoomKeyframes(TimelineModel model, VideoSegment removed)
    {
        for (int i = model.ZoomKeyframes.Count - 1; i >= 0; i--)
        {
            var keyframe = model.ZoomKeyframes[i];
            if (!model.ZoomKeyframeIntersects(keyframe, removed)) continue;
            if (model.IsZoomKeyframeShown(keyframe)) continue;

            _orphanedKeyframes.Add((i, keyframe));
            model.ZoomKeyframes.RemoveAt(i);
        }
    }

    protected override bool UndoCore(TimelineModel model)
    {
        if (_removedSegment is null) return false;
        model.Segments.Insert(_removedIndex, _removedSegment);

        // Collected back-to-front, so restore front-to-back or the saved indices shift.
        for (int i = _orphanedKeyframes.Count - 1; i >= 0; i--)
        {
            var (index, keyframe) = _orphanedKeyframes[i];
            model.ZoomKeyframes.Insert(Math.Min(index, model.ZoomKeyframes.Count), keyframe);
        }
        _orphanedKeyframes.Clear();

        return true;
    }
}

public class ReorderSegmentOperation : SegmentEditOperationBase
{
    private readonly int _fromIndex;
    private readonly int _toIndex;
    private SegmentListSnapshot? _snapshot;

    public override string Description => "Reorder Segment";

    public ReorderSegmentOperation(int fromIndex, int toIndex)
    {
        _fromIndex = fromIndex;
        _toIndex = toIndex;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        if (_fromIndex < 0 || _fromIndex >= model.Segments.Count) return NothingToDo();
        _snapshot = SegmentListSnapshot.Capture(model);
        var segment = model.Segments[_fromIndex];
        model.Segments.RemoveAt(_fromIndex);
        var insertAt = Math.Min(_toIndex, model.Segments.Count);
        model.Segments.Insert(insertAt, segment);
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        // Snapshot/restore so undo is always exact, even when Execute clamped an
        // append-past-end target (where index arithmetic could not be reversed).
        // SegmentListSnapshot.Restore already recalculates positions, so signal "no
        // recalculate needed" here to avoid a redundant second call.
        _snapshot?.Restore(model);
        return false;
    }
}

public class AppendVideoSegmentOperation : SegmentEditOperationBase
{
    private readonly VideoSegment _segment;

    public override string Description => "Append Recording";

    public AppendVideoSegmentOperation(VideoSegment segment)
    {
        _segment = segment ?? throw new ArgumentNullException(nameof(segment));
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        model.Segments.Add(_segment);
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        model.Segments.Remove(_segment);
        return true;
    }
}

/// <summary>
/// Inserts a full-frame segment on an absolute overlay track so adding a title card, imported
/// video, or appended recording covers the base edit instead of splitting and shifting it.
/// </summary>
public class InsertSegmentOnOverlayTrackOperation : SegmentEditOperationBase
{
    private readonly TimelineSegment _segment;
    private readonly TimeSpan _start;
    private readonly int _trackIndex;

    public override string Description => "Insert Segment on Overlay Track";

    /// <summary>
    /// Creates an overlay insert. A <paramref name="trackIndex"/> of -1 asks the model for the
    /// first non-colliding overlay lane; any other value is clamped to the overlay range.
    /// </summary>
    public InsertSegmentOnOverlayTrackOperation(TimelineSegment segment, TimeSpan start, int trackIndex = -1)
    {
        _segment = segment ?? throw new ArgumentNullException(nameof(segment));
        _start = start;
        _trackIndex = trackIndex;
    }

    /// <summary>
    /// Track used by the last successful execute, so UI code can select the lane that auto
    /// placement resolved without re-running collision logic.
    /// </summary>
    public int ResolvedTrackIndex { get; private set; }

    protected override bool ExecuteCore(TimelineModel model)
    {
        var start = ClampNonNegative(_start);
        int track = _trackIndex < 1
            ? model.FindFreeOverlayTrack(start, _segment.Duration)
            : Math.Max(1, _trackIndex);

        _segment.TrackIndex = track;
        // An explicitly requested lane gets the same no-overlap guarantee the auto-placed one
        // gets from FindFreeOverlayTrack, so which overload a caller reached for cannot decide
        // whether two segments end up sharing a row.
        _segment.Start = model.ResolveNonOverlappingStart(_segment, track, start);
        ResolvedTrackIndex = track;
        model.Segments.Add(_segment);
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        model.Segments.Remove(_segment);
        return true;
    }

    private static TimeSpan ClampNonNegative(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;
}

/// <summary>
/// Moves a full-frame segment between absolute overlay lanes and the contiguous base chain.
/// A lane holds mutually exclusive segments, so a drop onto occupied time is resolved to the
/// nearest free spot on that lane rather than stacked on top of what is already there.
/// Undo restores a full segment-list snapshot because base reflow and overlay z-order make a
/// hand-written inverse easy to get subtly wrong.
/// </summary>
public class MoveSegmentOnTrackOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly TimeSpan _newStart;
    private readonly int _newTrackIndex;
    private SegmentListSnapshot? _snapshot;
    private bool _didMove;

    public override string Description => "Move Segment on Track";

    /// <summary>
    /// Creates a track move. Moving to track 0 inserts into the base chain at the position
    /// implied by <paramref name="newStart"/>; moving off track 0 pins the current absolute
    /// start so the segment leaves the base chain without jumping.
    /// </summary>
    public MoveSegmentOnTrackOperation(string segmentId, TimeSpan newStart, int newTrackIndex)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _newStart = newStart;
        _newTrackIndex = newTrackIndex;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _didMove = false;

        int index = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (index < 0) return NothingToDo();

        _snapshot = SegmentListSnapshot.Capture(model);
        var segment = model.Segments[index];
        int targetTrack = Math.Max(TimelineModel.BaseTrackIndex, _newTrackIndex);

        if (targetTrack == TimelineModel.BaseTrackIndex)
        {
            model.Segments.RemoveAt(index);
            segment.TrackIndex = TimelineModel.BaseTrackIndex;
            model.RecalculateSegmentPositions();
            int insertAt = FindBaseInsertionIndex(model, ClampNonNegative(_newStart));
            model.Segments.Insert(insertAt, segment);
        }
        else
        {
            var start = segment.TrackIndex == TimelineModel.BaseTrackIndex
                ? segment.Start
                : ClampNonNegative(_newStart);
            segment.TrackIndex = targetTrack;
            // Overlap resolution comes LAST: the tail clamp can only pull a start backwards
            // (towards content), so running it afterwards could drop the segment straight back
            // on top of the neighbour this just cleared.
            segment.Start = model.ResolveNonOverlappingStart(
                segment, targetTrack, ClampToNoGap(model, segment, start));
        }

        _didMove = true;
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        if (!_didMove) return false;
        _snapshot?.Restore(model);
        return false;
    }

    /// <summary>
    /// Clamps an overlay segment's start so it can never begin after everything else has
    /// finished. Only the TAIL is defended: a start past the last covered instant would extend
    /// <see cref="TimelineModel.TotalSegmentsDuration"/> (max-End) into a range that nothing
    /// renders, so the project would gain duration made entirely of nothing.
    /// </summary>
    /// <remarks>
    /// This does NOT establish "the timeline is fully covered from 0 to its duration". Interior
    /// gaps are legitimate and reachable by other means — head-trimming an overlay vacates a
    /// range that <see cref="TimelineModel.GetSegmentAtTime"/> then resolves to null — and both
    /// consumers deliberately handle that: the export composer and the preview each render an
    /// empty frame for an uncovered instant rather than treating it as a bug. Clamping the head
    /// as well would move the out-point, which is the scene-shortening regression
    /// <c>AnchorOverlayOutPoint</c> exists to prevent. So the invariant is the narrower "no
    /// segment starts after the end of everything else", and uncovered interior time is a state
    /// consumers must support, not one this helper rules out.
    /// </remarks>
    private static TimeSpan ClampToNoGap(TimelineModel model, TimelineSegment moving, TimeSpan start)
    {
        var latestEnd = TimeSpan.Zero;
        foreach (var other in model.Segments)
        {
            if (ReferenceEquals(other, moving)) continue;
            if (other.End > latestEnd) latestEnd = other.End;
        }

        return start > latestEnd ? latestEnd : ClampNonNegative(start);
    }

    private static int FindBaseInsertionIndex(TimelineModel model, TimeSpan newStart)
    {
        for (int i = 0; i < model.Segments.Count; i++)
        {
            var segment = model.Segments[i];
            if (segment.TrackIndex == TimelineModel.BaseTrackIndex && newStart <= segment.Start)
                return i;
        }

        return model.Segments.Count;
    }

    private static TimeSpan ClampNonNegative(TimeSpan value) =>
        value < TimeSpan.Zero ? TimeSpan.Zero : value;
}

/// <summary>
/// Changes a text slide's editable animation window without touching the slide duration, so
/// timeline drag handles get undo/redo while the base track does not reflow unnecessarily.
/// </summary>
public class SetTextSlideTextWindowOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly TimeSpan _inStart;
    private readonly TimeSpan _outEnd;
    private TimeSpan _oldInStart;
    private TimeSpan? _oldOutEnd;

    /// <summary>Smallest authored text window allowed by drag handles when the slide is long enough.</summary>
    public static readonly TimeSpan MinTextWindow = TimeSpan.FromMilliseconds(200);

    public override string Description => "Set Text Slide Text Window";

    /// <summary>
    /// Creates a text-window edit. Inputs are clamped during execute because drag gestures may
    /// temporarily cross over or leave the segment bounds.
    /// </summary>
    public SetTextSlideTextWindowOperation(string segmentId, TimeSpan inStart, TimeSpan outEnd)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _inStart = inStart;
        _outEnd = outEnd;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        var slide = model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == _segmentId);
        if (slide is null) return NothingToDo();

        _oldInStart = slide.TextInStart;
        _oldOutEnd = slide.TextOutEnd;

        var window = ClampWindow(_inStart, _outEnd, slide.Duration);
        slide.TextInStart = window.Start;
        slide.TextOutEnd = window.End;
        return false;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        var slide = model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == _segmentId);
        if (slide is null) return false;

        slide.TextInStart = _oldInStart;
        slide.TextOutEnd = _oldOutEnd;
        return false;
    }

    private static (TimeSpan Start, TimeSpan End) ClampWindow(TimeSpan inStart, TimeSpan outEnd, TimeSpan duration)
    {
        duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
        if (duration <= TimeSpan.Zero)
            return (TimeSpan.Zero, TimeSpan.Zero);

        if (duration <= MinTextWindow)
            return (TimeSpan.Zero, duration);

        var start = Clamp(inStart, TimeSpan.Zero, duration);
        var end = Clamp(outEnd, TimeSpan.Zero, duration);
        if (end < start)
            end = start;

        if (end - start < MinTextWindow)
        {
            end = start + MinTextWindow;
            if (end > duration)
            {
                end = duration;
                start = end - MinTextWindow;
            }
        }

        return (start, end);
    }

    private static TimeSpan Clamp(TimeSpan value, TimeSpan min, TimeSpan max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }
}

/// <summary>
/// Splits a <see cref="VideoSegment"/> at the playhead position and inserts
/// a <see cref="TextSlideSegment"/> between the two halves. This keeps video
/// and audio in sync by creating two video segments whose source ranges
/// correspond to the content before and after the split point.
/// </summary>
public class SplitAndInsertTextSlideOperation : SplitAndInsertSegmentOperation
{
    public SplitAndInsertTextSlideOperation(TimeSpan splitTime, TextSlideSegment slide)
        : base(splitTime, slide, "Insert Text Slide")
    {
    }
}

/// <summary>
/// Inserts any base-track segment (a text slide, or a pasted copy of a video clip) at an
/// output time, splitting the base clip under that time so the insert ripples the rest of the
/// timeline right — the same insert-edit a text slide has always used.
/// </summary>
public class SplitAndInsertSegmentOperation : SegmentEditOperationBase
{
    private readonly TimeSpan _splitTime;
    private readonly TimelineSegment _slide;
    private readonly string _description;
    private SegmentListSnapshot? _snapshot;

    // Minted once and reused on redo, so later operations on the stack that target a half by
    // id (trim, speed, remove, transitions) still find it after an undo/redo round trip.
    private string? _firstHalfId;
    private string? _secondHalfId;

    public override string Description => _description;

    public SplitAndInsertSegmentOperation(TimeSpan splitTime, TimelineSegment segment, string description = "Insert Segment")
    {
        _slide = segment ?? throw new ArgumentNullException(nameof(segment));
        _splitTime = splitTime;
        _description = description;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _snapshot = SegmentListSnapshot.Capture(model);
        _slide.TrackIndex = TimelineModel.BaseTrackIndex;

        // Resolve what is at the split time the same way SplitSegmentAtTimeOperation does
        // (topmost covering segment). The slide itself goes onto the BASE chain, so when that
        // is an overlay the base-chain segment underneath is the one to divide instead.
        var target = model.GetSegmentAtTime(_splitTime).Segment;
        if (target is null || target.TrackIndex != TimelineModel.BaseTrackIndex ||
            !(_splitTime > target.Start && _splitTime < target.End))
        {
            target = model.Segments.FirstOrDefault(s =>
                s.TrackIndex == TimelineModel.BaseTrackIndex &&
                _splitTime > s.Start && _splitTime < s.End);
        }

        int splitIndex = target is null ? -1 : model.Segments.FindIndex(s => ReferenceEquals(s, target));

        if (splitIndex >= 0 && model.Segments[splitIndex] is VideoSegment video)
        {
            var localOffset = _splitTime - video.Start;

            // A split that would leave a degenerate half (see SplitSegmentAtTimeOperation.MinHalf)
            // snaps the slide to the nearer boundary instead of creating a sliver.
            if (localOffset < SplitSegmentAtTimeOperation.MinHalf)
            {
                model.Segments.Insert(splitIndex, _slide);
                return true;
            }

            if (video.Duration - localOffset < SplitSegmentAtTimeOperation.MinHalf)
            {
                model.Segments.Insert(splitIndex + 1, _slide);
                return true;
            }

            var sourceOffset = TimeSpan.FromTicks(
                (long)(localOffset.Ticks * video.SpeedFactor));

            var firstHalf = video with
            {
                // Same rule as SplitSegmentAtTimeOperation: detached-audio blocks point back
                // at their clip by id (AudioTrack.DetachedFromSegmentId), so when any exist the
                // first half keeps the original id. A fresh id would orphan them — Re-attach
                // would vanish and unmuting the clip would play the capture twice.
                Id = _firstHalfId ??= ReattachSegmentAudioOperation.HasDetachedAudio(model, video.Id)
                    ? video.Id
                    : Guid.NewGuid().ToString("N"),
                Duration = localOffset,
                SourceDuration = sourceOffset,
            };

            var secondHalf = video with
            {
                Id = _secondHalfId ??= Guid.NewGuid().ToString("N"),
                SourceStart = video.SourceStart + sourceOffset,
                Duration = video.Duration - localOffset,
                SourceDuration = video.SourceDuration - sourceOffset,
                // See SplitSegmentAtTimeOperation's identical fix: the record `with` above
                // otherwise copies the original video's InTransition onto this brand-new
                // (slide -> secondHalf) boundary, which was never configured by the user.
                InTransition = null,
            };

            model.Segments.RemoveAt(splitIndex);
            model.Segments.Insert(splitIndex, firstHalf);
            model.Segments.Insert(splitIndex + 1, _slide);
            model.Segments.Insert(splitIndex + 2, secondHalf);
        }
        else if (splitIndex >= 0 && model.Segments[splitIndex] is TextSlideSegment baseSlide)
        {
            // Inside a base text slide: split it like a clip, so the insert lands AT the
            // requested time instead of snapping back to the slide's start.
            var localOffset = _splitTime - baseSlide.Start;

            if (localOffset < SplitSegmentAtTimeOperation.MinHalf)
            {
                model.Segments.Insert(splitIndex, _slide);
                return true;
            }

            if (baseSlide.Duration - localOffset < SplitSegmentAtTimeOperation.MinHalf)
            {
                model.Segments.Insert(splitIndex + 1, _slide);
                return true;
            }

            var firstHalf = baseSlide with
            {
                Id = _firstHalfId ??= Guid.NewGuid().ToString("N"),
                Duration = localOffset,
            };

            // The text window is measured from the slide's own start, so shift it for the
            // second half: text that was due to appear (or disappear) after the insert point
            // still does so at the same moment of the slide, not one insert-offset late.
            var secondHalf = baseSlide with
            {
                Id = _secondHalfId ??= Guid.NewGuid().ToString("N"),
                Duration = baseSlide.Duration - localOffset,
                TextInStart = baseSlide.TextInStart > localOffset
                    ? baseSlide.TextInStart - localOffset
                    : TimeSpan.Zero,
                TextOutEnd = baseSlide.TextOutEnd is { } outEnd
                    ? (outEnd > localOffset ? outEnd - localOffset : TimeSpan.Zero)
                    : null,
                // A new, unconfigured boundary (see the video branch above).
                InTransition = null,
            };

            model.Segments.RemoveAt(splitIndex);
            model.Segments.Insert(splitIndex, firstHalf);
            model.Segments.Insert(splitIndex + 1, _slide);
            model.Segments.Insert(splitIndex + 2, secondHalf);
        }
        else if (splitIndex >= 0)
        {
            // Inside another kind of base segment: insert before it.
            model.Segments.Insert(splitIndex, _slide);
        }
        else
        {
            // Not inside any base segment: place after the last base segment that ends at or
            // before the split time. Counting overlay lanes here (as before) could land the
            // slide among overlays, whose positions are authored rather than re-flowed.
            int insertAt = -1;
            for (int i = 0; i < model.Segments.Count; i++)
            {
                var seg = model.Segments[i];
                if (seg.TrackIndex != TimelineModel.BaseTrackIndex) continue;
                if (_splitTime >= seg.End) insertAt = i + 1;
            }

            if (insertAt < 0)
            {
                // Before every base segment: in front of the first one (or at the start).
                insertAt = model.Segments.FindIndex(s => s.TrackIndex == TimelineModel.BaseTrackIndex);
                if (insertAt < 0) insertAt = 0;
            }

            model.Segments.Insert(insertAt, _slide);
        }

        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        // SegmentListSnapshot.Restore already recalculates positions, so signal "no
        // recalculate needed" here to avoid a redundant second call.
        _snapshot?.Restore(model);
        return false;
    }
}

/// <summary>
/// Splits the primary-track segment at a given output-timeline time into two
/// contiguous halves. Works for <see cref="VideoSegment"/> (splitting the source
/// range so audio/camera/clicks/zoom/cursor stay in sync) and
/// <see cref="TextSlideSegment"/> (splitting the duration). Total timeline
/// duration is unchanged, so nothing downstream shifts.
/// </summary>
public class SplitSegmentAtTimeOperation : SegmentEditOperationBase
{
    /// <summary>Minimum half duration so a split never produces a degenerate segment.</summary>
    public static readonly TimeSpan MinHalf = TimeSpan.FromMilliseconds(50);

    private readonly TimeSpan _splitTime;
    private SegmentListSnapshot? _snapshot;
    private bool _didSplit;

    // Minted once and reused on redo, so later operations on the stack that target a half by
    // id (trim, speed, remove, transitions) still find it after an undo/redo round trip.
    private string? _firstHalfId;
    private string? _secondHalfId;

    public override string Description => "Split";

    public SplitSegmentAtTimeOperation(TimeSpan splitTime)
    {
        _splitTime = splitTime;
    }

    /// <summary>True when the split actually occurred (a segment was divided).</summary>
    public bool DidSplit => _didSplit;

    protected override bool ExecuteCore(TimelineModel model)
    {
        _didSplit = false;

        // Split whatever is VISIBLE at the playhead — the topmost covering segment — rather
        // than the first one in list order. With overlay tracks those differ, and splitting
        // the hidden base clip under an overlay is an edit the user cannot see happening.
        var target = model.GetSegmentAtTime(_splitTime).Segment;
        int splitIndex = target is null
            ? -1
            : model.Segments.FindIndex(s => ReferenceEquals(s, target));

        // GetSegmentAtTime resolves the very end of the timeline to the last-ending segment,
        // which is not a split: require the time to fall strictly inside the segment.
        if (splitIndex >= 0 && !(_splitTime > target!.Start && _splitTime < target.End))
            splitIndex = -1;

        if (splitIndex < 0) return NothingToDo();

        var segment = model.Segments[splitIndex];
        var localOffset = _splitTime - segment.Start;

        // Reject splits that would create a degenerate half.
        if (localOffset < MinHalf || segment.Duration - localOffset < MinHalf)
            return NothingToDo();

        _snapshot = SegmentListSnapshot.Capture(model);

        TimelineSegment firstHalf;
        TimelineSegment secondHalf;

        if (segment is VideoSegment video)
        {
            var sourceOffset = TimeSpan.FromTicks((long)(localOffset.Ticks * video.SpeedFactor));
            firstHalf = video with
            {
                // Detached-audio blocks link back to their segment by id
                // (AudioTrack.DetachedFromSegmentId). Minting a fresh id here would orphan
                // them: Re-attach would no longer be offered, and the menu would fall back to
                // a plain unmute that plays the capture twice. So when such a link exists the
                // first half inherits the original id — the same rule
                // AutomaticTypingSpeedOperation applies to its first piece. The second half
                // stays muted (copied AudioMode), which is correct while the blocks play its
                // audio; after a re-attach it can be unmuted on its own.
                Id = _firstHalfId ??= ReattachSegmentAudioOperation.HasDetachedAudio(model, video.Id)
                    ? video.Id
                    : Guid.NewGuid().ToString("N"),
                Duration = localOffset,
                SourceDuration = sourceOffset,
            };
            secondHalf = video with
            {
                Id = _secondHalfId ??= Guid.NewGuid().ToString("N"),
                SourceStart = video.SourceStart + sourceOffset,
                Duration = video.Duration - localOffset,
                SourceDuration = video.SourceDuration - sourceOffset,
                // The boundary this InTransition described (predecessor -> original segment)
                // now belongs entirely to firstHalf, which correctly keeps it via the `with`
                // above. The record `with` expression otherwise copies EVERY property it
                // doesn't override -- including InTransition -- so secondHalf must explicitly
                // null it out, or the brand-new, purely-mechanical firstHalf -> secondHalf
                // boundary this split just created would incorrectly inherit and play the
                // original config (see the T8 "known bug" report in learnings.md).
                InTransition = null,
            };
        }
        else if (segment is TextSlideSegment slide)
        {
            firstHalf = slide with
            {
                Id = _firstHalfId ??= Guid.NewGuid().ToString("N"),
                Duration = localOffset,
            };
            secondHalf = slide with
            {
                Id = _secondHalfId ??= Guid.NewGuid().ToString("N"),
                Duration = slide.Duration - localOffset,
                // Same reasoning as the VideoSegment branch above: this is a new, unconfigured
                // boundary, not the original one.
                InTransition = null,
            };
        }
        else
        {
            // Neither a video nor a slide: nothing was split and nothing changed, so this must
            // report a no-op rather than push an undo entry that undoes nothing.
            return NothingToDo();
        }

        model.Segments.RemoveAt(splitIndex);
        model.Segments.Insert(splitIndex, firstHalf);
        model.Segments.Insert(splitIndex + 1, secondHalf);

        // RecalculateSegmentPositions re-derives starts for the base chain only, so an
        // overlay's second half would otherwise inherit the original's start and sit exactly
        // on top of the first half.
        if (segment.TrackIndex != TimelineModel.BaseTrackIndex)
        {
            firstHalf.Start = segment.Start;
            secondHalf.Start = segment.Start + localOffset;
        }

        _didSplit = true;
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        if (!_didSplit) return false;
        // SegmentListSnapshot.Restore already recalculates positions, so signal "no
        // recalculate needed" here to avoid a redundant second call.
        _snapshot?.Restore(model);
        return false;
    }
}

/// <summary>
/// Reorders a primary-track segment to a new index in <see cref="TimelineModel.Segments"/>.
/// <c>targetIndex</c> is expressed against the pre-move list, so it is shifted left by one when
/// the segment moves later in the list. <see cref="TimelineModel.RecalculateSegmentPositions"/>
/// then re-derives every segment's timeline position, because segments hold no absolute start
/// time of their own — output-time mapping is driven by the segments' actual timeline order.
/// </summary>
public class MoveSegmentOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly int _targetIndex;
    private SegmentListSnapshot? _snapshot;

    public override string Description => "Move Segment";

    public MoveSegmentOperation(string segmentId, int targetIndex)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _targetIndex = targetIndex;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _snapshot = SegmentListSnapshot.Capture(model);

        int fromIndex = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (fromIndex < 0) return NothingToDo();

        var segment = model.Segments[fromIndex];
        model.Segments.RemoveAt(fromIndex);

        // _targetIndex is expressed against the original list; once the segment is
        // removed, indices after it shift left by one.
        int insertAt = _targetIndex;
        if (insertAt > fromIndex) insertAt--;
        insertAt = Math.Clamp(insertAt, 0, model.Segments.Count);

        model.Segments.Insert(insertAt, segment);
        return true;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        // SegmentListSnapshot.Restore already recalculates positions, so signal "no
        // recalculate needed" here to avoid a redundant second call.
        _snapshot?.Restore(model);
        return false;
    }
}

/// <summary>
/// Ripple-trims one edge of a primary-track segment to a new output duration.
/// For a <see cref="VideoSegment"/> the source in/out points are adjusted together
/// with the output duration so the remaining footage — and its linked audio,
/// camera, clicks, zoom, and cursor — stay in sync. For a
/// <see cref="TextSlideSegment"/> only the duration changes. Following segments
/// re-flow magnetically via <see cref="TimelineModel.RecalculateSegmentPositions"/>.
/// </summary>
public class TrimSegmentEdgeOperation : SegmentEditOperationBase
{
    /// <summary>Minimum segment duration to prevent degenerate (zero-width) segments.</summary>
    public static readonly TimeSpan MinDuration = TimeSpan.FromMilliseconds(100);

    private readonly string _segmentId;
    private readonly bool _fromStart;
    private readonly TimeSpan _requestedDuration;

    private int _index = -1;
    private TimelineSegment? _previous;

    public override string Description => "Trim Segment";

    /// <param name="segmentId">Id of the segment to trim.</param>
    /// <param name="fromStart">True to trim the left (in) edge, false for the right (out) edge.</param>
    /// <param name="newDuration">Desired output duration of the segment after trimming.</param>
    public TrimSegmentEdgeOperation(string segmentId, bool fromStart, TimeSpan newDuration)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _fromStart = fromStart;
        _requestedDuration = newDuration;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _index = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (_index < 0) return NothingToDo();

        _previous = model.Segments[_index];

        // An overlay lives on a lane of mutually exclusive segments: a trim may not grow it
        // into a lane-mate (tail) or back over the previous one (head, whose out-point stays
        // put). Base-track segments ripple instead, so they need no clamp.
        var requestedDuration = _previous.IsOverlayTrack
            ? OverlayLaneLimits.ClampTrimDuration(model, _previous, _fromStart, _requestedDuration)
            : _requestedDuration;

        switch (_previous)
        {
            case VideoSegment video:
                model.Segments[_index] = TrimVideo(
                    video, _fromStart, requestedDuration, KnownSourceEnd(model, video));
                break;
            case TextSlideSegment slide:
                model.Segments[_index] = slide with { Duration = ClampDuration(requestedDuration) };
                break;
            default:
                // Produce a new record rather than mutating _previous in place — _previous
                // is the snapshot Undo restores, so writing through it would make undo a no-op.
                model.Segments[_index] = _previous with { Duration = ClampDuration(requestedDuration) };
                break;
        }

        AnchorOverlayOutPoint(model.Segments[_index], _previous);
        return true;
    }

    /// <summary>
    /// Keeps a head-trimmed OVERLAY segment's out-point where it was, by moving its
    /// <see cref="TimelineSegment.Start"/> forward to absorb the duration change.
    /// </summary>
    /// <remarks>
    /// Trimming only ever rewrites <see cref="TimelineSegment.Duration"/> (plus the source
    /// range). On the base chain that is enough, because
    /// <see cref="TimelineModel.RecalculateSegmentPositions"/> re-derives every base
    /// <see cref="TimelineSegment.Start"/> afterwards and the timeline ripples. An overlay
    /// segment's start is authored, so the re-flow deliberately leaves it alone — which meant
    /// a left-edge trim held the start still and pulled the RIGHT edge in instead. When that
    /// overlay was the last-ending segment it also shortened
    /// <see cref="TimelineModel.TotalSegmentsDuration"/>, so the whole scene got shorter
    /// while the user was dragging the other end of the clip.
    /// Start is clamped at zero; a head pulled out past the timeline origin can only extend
    /// the out-point, since there is nowhere further left to go.
    /// </remarks>
    private void AnchorOverlayOutPoint(TimelineSegment trimmed, TimelineSegment previous)
    {
        if (!_fromStart || previous.TrackIndex == TimelineModel.BaseTrackIndex) return;

        var outPoint = previous.Start + previous.Duration;
        var newStart = outPoint - trimmed.Duration;
        trimmed.Start = newStart < TimeSpan.Zero ? TimeSpan.Zero : newStart;
    }

    /// <summary>
    /// Applies an edge trim to <paramref name="video"/> and returns the resulting segment,
    /// without touching any model. Public and static so a caller previewing a trim it has
    /// not committed yet (the editor's live trim-edge preview) resolves the SAME in/out
    /// points this operation will write on release — see
    /// <see cref="ResolveEdgeSourceTime"/>.
    /// </summary>
    /// <param name="sourceEnd">
    /// Where the segment's source file really ends, when known (see
    /// <see cref="KnownSourceEnd"/>). Bounds the out edge so it cannot be dragged past the
    /// last recorded frame. Null leaves the out edge unbounded, as before. A segment that
    /// already extends past it is never shortened by the bound — only further growth is
    /// refused.
    /// </param>
    public static VideoSegment TrimVideo(
        VideoSegment video, bool fromStart, TimeSpan requestedDuration, TimeSpan? sourceEnd = null)
    {
        double speed = video.SpeedFactor != 0 ? video.SpeedFactor : 1.0;
        var newDuration = ClampDuration(requestedDuration);

        if (!fromStart)
        {
            // Right (out) edge: keep the in-point, change how much footage plays.
            var newSourceDuration = TimeSpan.FromTicks((long)(newDuration.Ticks * speed));
            if (sourceEnd is { } end && end > video.SourceStart)
            {
                var available = end - video.SourceStart;
                if (available < video.SourceDuration) available = video.SourceDuration;
                if (newSourceDuration > available)
                {
                    // Keep SourceDuration = Duration x SpeedFactor: re-derive the duration
                    // from the capped footage rather than clamping one side alone.
                    newSourceDuration = available;
                    newDuration = TimeSpan.FromTicks((long)(available.Ticks / speed));
                }
            }

            return video with
            {
                Duration = newDuration,
                SourceDuration = newSourceDuration,
            };
        }

        // Left (in) edge: the head moves. Growing reveals earlier footage (limited by
        // SourceStart >= 0); shrinking advances the in-point. The out-point is fixed.
        var durationDelta = newDuration - video.Duration;
        var sourceDelta = TimeSpan.FromTicks((long)(durationDelta.Ticks * speed));
        var newSourceStart = video.SourceStart - sourceDelta;

        if (newSourceStart < TimeSpan.Zero)
        {
            // Not enough source before the in-point: clamp to the start of the file.
            sourceDelta = video.SourceStart;
            newSourceStart = TimeSpan.Zero;
            durationDelta = TimeSpan.FromTicks((long)(sourceDelta.Ticks / speed));
            newDuration = ClampDuration(video.Duration + durationDelta);
        }

        var trimmedSourceDuration = TimeSpan.FromTicks((long)(newDuration.Ticks * speed));
        return video with
        {
            SourceStart = newSourceStart,
            Duration = newDuration,
            SourceDuration = trimmedSourceDuration,
        };
    }

    /// <summary>
    /// What a live preview of an uncommitted edge trim should show: the duration the segment
    /// would REALLY end up with, and the source instant whose frame the user is choosing —
    /// the frame that ends up first (in edge) or last (out edge) in the trimmed segment.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Derived from <see cref="TrimVideo"/> rather than reimplementing its arithmetic, so a
    /// live preview cannot drift from what the commit writes. Both clamps matter to the
    /// caller: the minimum duration, and (on the in edge) the available head, which can make
    /// the effective duration SHORTER than the one requested — a readout showing the request
    /// would then contradict the edit that lands.
    /// </para>
    /// <para>
    /// The out-point a trim produces is EXCLUSIVE, so previewing it verbatim would show the
    /// first frame the trim throws away. Stepping back <see cref="OutPointPreviewInset"/>
    /// (1 ms — less than one frame at any real frame rate, but more than the tick-truncation
    /// tolerance <see cref="Mixtri.Core.Processing.FrameTimeConverter.FrameBoundaryTolerance"/>
    /// that frame lookup now applies) always lands on the last frame that begins before the
    /// out-point — the last frame the trimmed segment plays — whatever fps the source has. A
    /// single tick is no longer enough: the tolerance snaps a time one tick short of a frame
    /// boundary onto that boundary, which is exactly the frame the trim discards.
    /// </para>
    /// </remarks>
    /// <summary>How far inside an exclusive out-point the right-edge trim preview samples.</summary>
    public static readonly TimeSpan OutPointPreviewInset =
        Mixtri.Core.Processing.FrameTimeConverter.InsideBoundaryInset;

    public static (TimeSpan EffectiveDuration, TimeSpan SourceTime) ResolveEdgePreview(
        VideoSegment video, bool fromStart, TimeSpan requestedDuration, TimeSpan? sourceEnd = null)
    {
        var trimmed = TrimVideo(video, fromStart, requestedDuration, sourceEnd);
        if (fromStart) return (trimmed.Duration, trimmed.SourceStart);

        var lastKept = trimmed.SourceStart + trimmed.SourceDuration - OutPointPreviewInset;
        return (trimmed.Duration, lastKept < trimmed.SourceStart ? trimmed.SourceStart : lastKept);
    }

    private static TimeSpan ClampDuration(TimeSpan requested) =>
        requested < MinDuration ? MinDuration : requested;

    /// <summary>
    /// The source-file end a trim of <paramref name="video"/> must respect, or null when the
    /// model does not know it.
    /// </summary>
    /// <remarks>
    /// Only the PRIMARY recording's length is on the timeline (<see cref="TimelineModel.Duration"/>,
    /// seeded from the project). Appended recordings carry no file length on their segments, so
    /// they stay unbounded; a legacy model with no <see cref="TimelineModel.PrimaryVideoFilePath"/>
    /// cannot tell primary segments from appended ones and is left unbounded too.
    /// </remarks>
    public static TimeSpan? KnownSourceEnd(TimelineModel model, VideoSegment video)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(video);

        if (model.Duration <= TimeSpan.Zero || string.IsNullOrEmpty(model.PrimaryVideoFilePath))
            return null;

        return string.Equals(video.VideoFilePath, model.PrimaryVideoFilePath, StringComparison.OrdinalIgnoreCase)
            ? model.Duration
            : null;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        if (_previous is null) return false;
        int index = ResolveSegmentIndex(model, _segmentId, _index);
        if (index < 0) return false;
        model.Segments[index] = _previous;
        return true;
    }
}

/// <summary>
/// Changes the playback speed of a <see cref="VideoSegment"/>. The source in/out points
/// are deliberately left alone — the SAME footage plays, just faster or slower — so the
/// output <see cref="TimelineSegment.Duration"/> is re-derived as
/// <c>SourceDuration ÷ speed</c> (the invariant every other segment path already assumes,
/// e.g. <see cref="TrimSegmentEdgeOperation"/>'s <c>SourceDuration = Duration × SpeedFactor</c>).
/// Following base-track segments re-flow magnetically via
/// <see cref="TimelineModel.RecalculateSegmentPositions"/>.
/// </summary>
/// <remarks>
/// This is the segment-timeline counterpart of the legacy clip-based
/// <see cref="ApplyClipSpeedOperation"/>, which only ever operated on
/// <see cref="TimelineModel.Clips"/> — a list the segment-based editor never populates,
/// so speed was unreachable in the UI until this existed.
/// Linked source-time data (audio, clicks, cursor, zoom) needs no rewriting here: it is
/// all resolved through the owning segment's speed factor at render/export time.
/// </remarks>
public class ChangeSegmentSpeedOperation : SegmentEditOperationBase
{
    /// <summary>Slowest supported playback (10× slow motion).</summary>
    public const double MinSpeed = 0.1;

    /// <summary>Fastest supported playback.</summary>
    public const double MaxSpeed = 10.0;

    /// <summary>Speeds within this distance of each other are treated as identical.</summary>
    private const double SpeedEpsilon = 0.001;

    private readonly string _segmentId;
    private readonly double _requestedSpeed;

    private int _index = -1;
    private TimelineSegment? _previous;

    public override string Description => "Change Speed";

    /// <param name="segmentId">Id of the video segment to re-time.</param>
    /// <param name="speed">Playback speed; 1.0 = normal, 2.0 = 2× fast, 0.5 = half speed.</param>
    public ChangeSegmentSpeedOperation(string segmentId, double speed)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _requestedSpeed = speed;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _index = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (_index < 0) return NothingToDo();
        if (model.Segments[_index] is not VideoSegment video) return NothingToDo();

        double requestedSpeed = ClampSpeed(_requestedSpeed);
        double oldSpeed = video.SpeedFactor > 0 ? video.SpeedFactor : 1.0;

        // SourceDuration is the authoritative amount of footage the segment plays. Older
        // projects (and any segment built without it) can carry zero, in which case the
        // footage is whatever the current duration covers at the current speed.
        var sourceDuration = video.SourceDuration > TimeSpan.Zero
            ? video.SourceDuration
            : TimeSpan.FromTicks((long)(video.Duration.Ticks * oldSpeed));

        double newSpeed = CapSpeedToMinDuration(requestedSpeed, sourceDuration);
        if (Math.Abs(newSpeed - oldSpeed) < SpeedEpsilon) return NothingToDo();

        var newDuration = TimeSpan.FromTicks((long)(sourceDuration.Ticks / newSpeed));

        // Slowing an overlay lengthens it, which must not run it into the next lane-mate:
        // speed up the request just enough to fit the free gap (never past the current length).
        if (video.IsOverlayTrack)
        {
            var maxDuration = OverlayLaneLimits.MaxTailDuration(model, video);
            if (maxDuration is { } limit && newDuration > limit)
            {
                if (limit < video.Duration) limit = video.Duration;
                if (newDuration > limit)
                {
                    newSpeed = Math.Min(MaxSpeed, sourceDuration.Ticks / (double)limit.Ticks);
                    if (Math.Abs(newSpeed - oldSpeed) < SpeedEpsilon) return NothingToDo();
                    newDuration = TimeSpan.FromTicks((long)(sourceDuration.Ticks / newSpeed));
                    if (newDuration > limit) newDuration = limit;
                }
            }
        }

        _previous = video;
        model.Segments[_index] = video with
        {
            SpeedFactor = newSpeed,
            Duration = newDuration,
            SourceDuration = sourceDuration,
        };

        return true;
    }

    /// <summary>
    /// Lowers <paramref name="speed"/> as far as it takes for <paramref name="sourceDuration"/>
    /// of footage to still occupy <see cref="TrimSegmentEdgeOperation.MinDuration"/> of output.
    /// </summary>
    /// <remarks>
    /// The degenerate-segment guard has to move the SPEED, not the duration. Clamping
    /// <see cref="TimelineSegment.Duration"/> up while leaving <see cref="VideoSegment.SpeedFactor"/>
    /// and <see cref="VideoSegment.SourceDuration"/> alone silently breaks the
    /// <c>SourceDuration = Duration × SpeedFactor</c> invariant that every other segment
    /// operation computes with — <see cref="SplitSegmentAtTimeOperation"/> derives the split
    /// offset as <c>Duration × SpeedFactor</c> and subtracts it from <c>SourceDuration</c>,
    /// so a clamped segment could produce a NEGATIVE second half.
    /// <para>
    /// When the footage is so short that even <see cref="MinSpeed"/> cannot stretch it to
    /// <c>MinDuration</c>, the speed floor wins and the segment stays shorter than the
    /// minimum: such a segment was already degenerate before this edit, and keeping the
    /// invariant intact matters more than the floor.
    /// </para>
    /// </remarks>
    private static double CapSpeedToMinDuration(double speed, TimeSpan sourceDuration)
    {
        long minTicks = TrimSegmentEdgeOperation.MinDuration.Ticks;
        if (sourceDuration.Ticks <= 0 || speed <= 0) return speed;
        if (sourceDuration.Ticks / speed >= minTicks) return speed;

        return ClampSpeed((double)sourceDuration.Ticks / minTicks);
    }

    private static double ClampSpeed(double speed) =>
        double.IsNaN(speed) ? 1.0 : Math.Clamp(speed, MinSpeed, MaxSpeed);

    protected override bool UndoCore(TimelineModel model)
    {
        if (_previous is null) return false;
        int index = ResolveSegmentIndex(model, _segmentId, _index);
        if (index < 0) return false;
        model.Segments[index] = _previous;
        return true;
    }
}

/// <summary>
/// Chooses what a segment's recorded audio does while the segment plays at a speed other
/// than 1.0: time-stretch it to fit, play it at its native rate, or drop it.
/// </summary>
/// <remarks>
/// Deliberately independent of <see cref="ChangeSegmentSpeedOperation"/> — the mode is a
/// preference that survives further speed changes (including a trip back through 1.0 and
/// out again), so re-timing a segment must not silently reset a user who has already said
/// "mute this one". <c>ExecuteCore</c>/<c>UndoCore</c> return <c>false</c> because nothing
/// moves: this edit changes no segment's position or duration.
/// </remarks>
public class ChangeSegmentAudioModeOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly SegmentAudioMode _mode;

    private int _index = -1;
    private SegmentAudioMode _previousMode;

    public override string Description => "Change Segment Audio";

    /// <param name="segmentId">Id of the video segment to change.</param>
    /// <param name="mode">What its audio should do while the segment is speed-adjusted.</param>
    public ChangeSegmentAudioModeOperation(string segmentId, SegmentAudioMode mode)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _mode = mode;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _index = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (_index < 0) return NothingToDo();
        if (model.Segments[_index] is not VideoSegment video) return NothingToDo();
        if (video.AudioMode == _mode) return NothingToDo();

        _previousMode = video.AudioMode;
        video.AudioMode = _mode;
        return false;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        int index = ResolveSegmentIndex(model, _segmentId, _index);
        if (index < 0) return false;
        if (model.Segments[index] is not VideoSegment video) return false;

        video.AudioMode = _previousMode;
        return false;
    }
}

/// <summary>
/// Mutes or unmutes ONE recorded channel (system or microphone) of a single video segment —
/// the "individual sound segment" the user sees as one block on the system or mic lane.
/// </summary>
/// <remarks>
/// Distinct from <see cref="ChangeSegmentAudioModeOperation"/>, which silences every channel
/// of the segment at once. Touches no positions, so it never asks for a re-flow.
/// </remarks>
public class SetSegmentAudioChannelMuteOperation : SegmentEditOperationBase
{
    private readonly string _segmentId;
    private readonly SegmentAudioChannels _channels;
    private readonly bool _muted;

    private int _index = -1;
    private bool _applied;
    private SegmentAudioChannels _previous;

    public override string Description => _muted ? "Mute Segment Audio" : "Unmute Segment Audio";

    /// <param name="segmentId">Id of the video segment to change.</param>
    /// <param name="channels">Which recorded channel(s) to change.</param>
    /// <param name="muted"><c>true</c> to silence them on this segment, <c>false</c> to restore them.</param>
    public SetSegmentAudioChannelMuteOperation(string segmentId, SegmentAudioChannels channels, bool muted)
    {
        _segmentId = segmentId ?? throw new ArgumentNullException(nameof(segmentId));
        _channels = channels;
        _muted = muted;
    }

    protected override bool ExecuteCore(TimelineModel model)
    {
        _applied = false;
        if (_channels == SegmentAudioChannels.None) return NothingToDo();

        _index = model.Segments.FindIndex(s => s.Id == _segmentId);
        if (_index < 0) return NothingToDo();
        if (model.Segments[_index] is not VideoSegment video) return NothingToDo();

        var next = _muted
            ? video.MutedAudioChannels | _channels
            : video.MutedAudioChannels & ~_channels;
        if (next == video.MutedAudioChannels) return NothingToDo();

        _previous = video.MutedAudioChannels;
        video.MutedAudioChannels = next;
        _applied = true;
        return false;
    }

    protected override bool UndoCore(TimelineModel model)
    {
        if (!_applied) return false;
        if (_index < 0 || _index >= model.Segments.Count) return false;
        if (model.Segments[_index] is not VideoSegment video || video.Id != _segmentId) return false;

        video.MutedAudioChannels = _previous;
        return false;
    }
}


/// <summary>
/// Free-gap arithmetic for resizing a segment that sits on an overlay lane, where lane-mates
/// may never overlap (see <see cref="TimelineModel.TrackRangeIsFree"/>).
/// </summary>
internal static class OverlayLaneLimits
{
    /// <summary>
    /// The longest <paramref name="segment"/> can be with its start fixed before it would
    /// reach the next lane-mate, or null when nothing follows it on the lane.
    /// </summary>
    public static TimeSpan? MaxTailDuration(TimelineModel model, TimelineSegment segment)
    {
        TimeSpan? nextStart = null;
        foreach (var other in model.Segments)
        {
            if (ReferenceEquals(other, segment) || other.TrackIndex != segment.TrackIndex) continue;
            if (other.Start < segment.Start) continue;
            if (nextStart is null || other.Start < nextStart) nextStart = other.Start;
        }

        return nextStart is { } n ? n - segment.Start : null;
    }

    /// <summary>
    /// Clamps a requested trim duration to the free gap. A segment that ALREADY exceeds its gap
    /// (legacy project) is never forced shorter than it is now by the clamp itself.
    /// </summary>
    public static TimeSpan ClampTrimDuration(
        TimelineModel model, TimelineSegment segment, bool fromStart, TimeSpan requested)
    {
        TimeSpan? maxDuration;
        if (!fromStart)
        {
            maxDuration = MaxTailDuration(model, segment);
        }
        else
        {
            // Head trim keeps the out-point, so growth reaches back toward the previous mate.
            TimeSpan? prevEnd = null;
            foreach (var other in model.Segments)
            {
                if (ReferenceEquals(other, segment) || other.TrackIndex != segment.TrackIndex) continue;
                if (other.Start >= segment.Start) continue;
                if (prevEnd is null || other.End > prevEnd) prevEnd = other.End;
            }

            maxDuration = prevEnd is { } p ? segment.End - p : null;
        }

        if (maxDuration is not { } limit) return requested;
        if (limit < segment.Duration) limit = segment.Duration;
        return requested > limit ? limit : requested;
    }
}
