using Mixtri.Core.Models;
using Mixtri.Core.Processing;
using Mixtri.Core.Settings;
using Mixtri.Core.Timeline;

namespace Mixtri.Tests;

/// <summary>
/// Editor UX refinement: timeline density metrics, splitter clamps, pasting a clip copy with
/// a ripple insert, paste-style, and the overlay text layout the in-place editor mirrors.
/// </summary>
[TestClass]
public sealed class EditorUxRefinementTests
{
    private const string Primary = @"C:\rec\primary\video.mp4";

    private static TimelineModel TenSecondTimeline()
    {
        var model = new TimelineModel { PrimaryVideoFilePath = Primary };
        model.Segments.Add(new VideoSegment
        {
            VideoFilePath = Primary,
            SourceStart = TimeSpan.Zero,
            SourceDuration = TimeSpan.FromSeconds(10),
            Duration = TimeSpan.FromSeconds(10),
        });
        model.RecalculateSegmentPositions();
        return model;
    }

    [TestMethod]
    public void CompactDensity_IsShorterThanComfortable_ForEveryLane()
    {
        var c = TimelineLayoutMetrics.Compact;
        var f = TimelineLayoutMetrics.Comfortable;

        Assert.IsTrue(c.NaturalHeight(true, true, true, true) < f.NaturalHeight(true, true, true, true));
        Assert.IsTrue(c.TrackRowPitch < f.TrackRowPitch);
        // A lane must still fit its blocks: padding never eats the band.
        Assert.IsTrue(c.OverlayVideoTrackHeight - 2 * c.OverlayVideoTrackPadding > 20);
        Assert.IsTrue(c.ZoomBandHeight - 2 * c.ZoomChipPadding >= 14);
        // An empty text lane collapses to a slim strip in Compact.
        Assert.IsTrue(c.EmptyTextRowHeight < c.TextRowHeight);
    }

    [TestMethod]
    public void TimelineHeight_IsClampedSoThePreviewAndOneTrackSurvive()
    {
        double shared = 800;
        Assert.AreEqual(EditorLayoutSettings.MinTimelineHeight, EditorLayoutSettings.ClampTimelineHeight(10, shared));
        Assert.AreEqual(shared - EditorLayoutSettings.MinPreviewHeight, EditorLayoutSettings.ClampTimelineHeight(5000, shared));
        Assert.AreEqual(300, EditorLayoutSettings.ClampTimelineHeight(300, shared));
        Assert.AreEqual(EditorLayoutSettings.MinTimelineHeight, EditorLayoutSettings.ClampTimelineHeight(double.NaN, shared));

        // A self-sizing timeline may not take more than its share of the editor.
        Assert.IsTrue(EditorLayoutSettings.MaxAutoTimelineHeight(800) <= 800 * EditorLayoutSettings.MaxAutoTimelineFraction);
    }

    [TestMethod]
    public void PastingAClipCopy_SplitsAtThePlayheadAndRipples_AndUndoRestores()
    {
        var model = TenSecondTimeline();
        var manager = new UndoRedoManager(model);
        var original = (VideoSegment)model.Segments[0];
        var copy = original with { Id = Guid.NewGuid().ToString("N"), SpeedFactor = 2.0, Duration = TimeSpan.FromSeconds(5) };

        manager.Execute(new SplitAndInsertSegmentOperation(TimeSpan.FromSeconds(4), copy, "Paste Clip"));

        Assert.AreEqual(3, model.Segments.Count);
        Assert.AreEqual(copy.Id, model.Segments[1].Id);
        Assert.AreEqual(TimeSpan.FromSeconds(4), model.Segments[1].Start);
        Assert.AreEqual(2.0, ((VideoSegment)model.Segments[1]).SpeedFactor);
        Assert.AreEqual(TimeSpan.FromSeconds(9), model.Segments[2].Start);
        Assert.AreEqual(TimeSpan.FromSeconds(15), model.Segments.Max(s => s.End));

        manager.Undo();
        Assert.AreEqual(1, model.Segments.Count);
        Assert.AreEqual(TimeSpan.FromSeconds(10), model.Segments[0].Duration);
    }

    [TestMethod]
    public void PastingIntoAClipWithDetachedAudio_KeepsItsIdOnTheFirstHalf_SoReattachStillWorks()
    {
        var model = TenSecondTimeline();
        var manager = new UndoRedoManager(model);
        var original = (VideoSegment)model.Segments[0];
        model.AudioTracks.Add(new AudioTrack { DetachedFromSegmentId = original.Id });
        var copy = original with { Id = Guid.NewGuid().ToString("N"), Duration = TimeSpan.FromSeconds(2) };

        manager.Execute(new SplitAndInsertSegmentOperation(TimeSpan.FromSeconds(4), copy, "Paste Clip"));

        Assert.AreEqual(3, model.Segments.Count);
        Assert.AreEqual(original.Id, model.Segments[0].Id, "The detached block must still find its clip.");
        Assert.IsTrue(ReattachSegmentAudioOperation.HasDetachedAudio(model, model.Segments[0].Id));
        Assert.AreNotEqual(original.Id, model.Segments[2].Id);

        // Redo reuses the same ids, so later operations that target a half still find it.
        var secondHalfId = model.Segments[2].Id;
        manager.Undo();
        Assert.AreEqual(1, model.Segments.Count);
        manager.Redo();
        Assert.AreEqual(original.Id, model.Segments[0].Id);
        Assert.AreEqual(secondHalfId, model.Segments[2].Id);
    }

    [TestMethod]
    public void PastingInsideABaseTextSlide_SplitsItAtThePlayhead_AndUndoRestores()
    {
        var model = new TimelineModel();
        var title = new TextSlideSegment
        {
            Text = "Title",
            Duration = TimeSpan.FromSeconds(10),
            TextInStart = TimeSpan.FromSeconds(6),
            TextOutEnd = TimeSpan.FromSeconds(9),
        };
        model.Segments.Add(title);
        model.RecalculateSegmentPositions();
        var manager = new UndoRedoManager(model);
        var clip = new VideoSegment
        {
            VideoFilePath = Primary,
            SourceDuration = TimeSpan.FromSeconds(3),
            Duration = TimeSpan.FromSeconds(3),
        };

        manager.Execute(new SplitAndInsertSegmentOperation(TimeSpan.FromSeconds(4), clip, "Paste Clip"));

        Assert.AreEqual(3, model.Segments.Count);
        Assert.AreSame(clip, model.Segments[1]);
        Assert.AreEqual(TimeSpan.FromSeconds(4), clip.Start, "The paste lands at the playhead, not at the slide's start.");

        var first = (TextSlideSegment)model.Segments[0];
        var second = (TextSlideSegment)model.Segments[2];
        Assert.AreEqual(TimeSpan.FromSeconds(4), first.Duration);
        Assert.AreEqual(TimeSpan.FromSeconds(6), second.Duration);
        Assert.AreEqual(TimeSpan.FromSeconds(7), second.Start);
        Assert.AreEqual("Title", second.Text);
        // The text window keeps its place within the slide: it appeared 6s in, i.e. 2s into
        // the second half, and left 9s in, i.e. 5s into it.
        Assert.AreEqual(TimeSpan.FromSeconds(2), second.TextInStart);
        Assert.AreEqual(TimeSpan.FromSeconds(5), second.TextOutEnd);
        Assert.IsNull(second.InTransition);

        manager.Undo();
        Assert.AreEqual(1, model.Segments.Count);
        Assert.AreEqual(TimeSpan.FromSeconds(10), model.Segments[0].Duration);
        Assert.AreEqual(title.Id, model.Segments[0].Id);
    }

    [TestMethod]
    public void PastingNearABaseTextSlidesEdge_SnapsInsteadOfLeavingASliver()
    {
        var model = new TimelineModel();
        model.Segments.Add(new TextSlideSegment { Text = "Title", Duration = TimeSpan.FromSeconds(10) });
        model.RecalculateSegmentPositions();
        var clip = new VideoSegment
        {
            VideoFilePath = Primary,
            SourceDuration = TimeSpan.FromSeconds(3),
            Duration = TimeSpan.FromSeconds(3),
        };

        new SplitAndInsertSegmentOperation(TimeSpan.FromSeconds(9.99), clip, "Paste Clip").Execute(model);

        Assert.AreEqual(2, model.Segments.Count);
        Assert.AreSame(clip, model.Segments[1]);
        Assert.AreEqual(TimeSpan.FromSeconds(10), model.Segments[0].Duration);
    }

    [TestMethod]
    public void PasteOverlayStyle_CopiesTheLookButKeepsTextAndTiming_AndUndoes()
    {
        var model = TenSecondTimeline();
        var manager = new UndoRedoManager(model);
        var source = new TextOverlaySegment
        {
            Text = "Source", FontFamily = "Georgia", FontSize = 64, TextColor = "#FF0000",
            Background = TextOverlayBackground.AccentBar, Anchor = TextOverlayAnchor.TopLeft,
        };
        var target = new TextOverlaySegment { Text = "Keep me", Start = TimeSpan.FromSeconds(2), Duration = TimeSpan.FromSeconds(3) };
        model.TextOverlays.Add(source);
        model.TextOverlays.Add(target);

        manager.Execute(new ApplyTextOverlayStyleOperation(source, [target.Id]));

        var pasted = model.TextOverlays.Single(o => o.Id == target.Id);
        Assert.AreEqual("Georgia", pasted.FontFamily);
        Assert.AreEqual(64, pasted.FontSize);
        Assert.AreEqual(TextOverlayBackground.AccentBar, pasted.Background);
        Assert.AreEqual(TextOverlayAnchor.TopLeft, pasted.Anchor);
        Assert.AreEqual("Keep me", pasted.Text);
        Assert.AreEqual(TimeSpan.FromSeconds(2), pasted.Start);

        manager.Undo();
        var restored = model.TextOverlays.Single(o => o.Id == target.Id);
        Assert.AreEqual("Segoe UI", restored.FontFamily);
        Assert.AreEqual(TextOverlayBackground.Solid, restored.Background);
    }

    [TestMethod]
    public void ApplySlideStyleToAll_LeavesEachSlidesTextAndWindow()
    {
        var model = new TimelineModel();
        var source = new TextSlideSegment { Text = "A", FontFamily = "Impact", BackgroundColor = "#123456", Duration = TimeSpan.FromSeconds(3) };
        var other = new TextSlideSegment { Text = "B", Duration = TimeSpan.FromSeconds(4), TextInStart = TimeSpan.FromSeconds(1) };
        model.Segments.Add(source);
        model.Segments.Add(other);
        model.RecalculateSegmentPositions();
        var manager = new UndoRedoManager(model);

        manager.Execute(new ApplyTextSlideStyleOperation(source, model.Segments.Select(s => s.Id)));

        var b = model.Segments.OfType<TextSlideSegment>().Single(s => s.Id == other.Id);
        Assert.AreEqual("Impact", b.FontFamily);
        Assert.AreEqual("#123456", b.BackgroundColor);
        Assert.AreEqual("B", b.Text);
        Assert.AreEqual(TimeSpan.FromSeconds(1), b.TextInStart);

        manager.Undo();
        Assert.AreEqual("Segoe UI", model.Segments.OfType<TextSlideSegment>().Single(s => s.Id == other.Id).FontFamily);
    }

    [TestMethod]
    public void StyleUndo_KeepsObjectIdentity_SoEarlierInsertUndoStillRemovesIt()
    {
        var model = TenSecondTimeline();
        var manager = new UndoRedoManager(model);
        var slide = new TextSlideSegment { Text = "Title", Duration = TimeSpan.FromSeconds(2) };
        var source = new TextSlideSegment { FontFamily = "Impact" };

        manager.Execute(new InsertSegmentOnOverlayTrackOperation(slide, TimeSpan.FromSeconds(1)));
        manager.Execute(new ApplyTextSlideStyleOperation(source, [slide.Id]));

        // A text edit made after the style paste must survive undoing the style.
        slide.Text = "Edited";
        manager.Undo();
        Assert.AreSame(slide, model.Segments.OfType<TextSlideSegment>().Single());
        Assert.AreEqual("Edited", slide.Text);
        Assert.AreEqual("Segoe UI", slide.FontFamily);

        manager.Undo();
        Assert.AreEqual(0, model.Segments.OfType<TextSlideSegment>().Count());

        manager.Redo();
        Assert.AreEqual(1, model.Segments.OfType<TextSlideSegment>().Count());
    }

    [TestMethod]
    public void OverlayTextLayout_ScalesTheFontWithFrameHeight_AndInsetsByPadding()
    {
        var overlay = new TextOverlaySegment { FontSize = 42, PaddingScale = 0.35 };

        var (box1080, text1080, font1080) = TextOverlayRenderer.ComputeTextLayout(overlay, 1920, 1080);
        var (_, _, font540) = TextOverlayRenderer.ComputeTextLayout(overlay, 960, 540);

        Assert.AreEqual(42f, font1080, 0.001f);
        Assert.AreEqual(21f, font540, 0.001f);

        double padding = 0.35 * 42;
        Assert.AreEqual(box1080.X + padding, text1080.X, 0.001);
        Assert.AreEqual(box1080.Width - 2 * padding, text1080.Width, 0.001);
    }
}
