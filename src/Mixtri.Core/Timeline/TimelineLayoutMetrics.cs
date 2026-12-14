namespace Mixtri.Core.Timeline;

/// <summary>How tightly the editor timeline packs its lanes.</summary>
public enum TimelineDensity
{
    /// <summary>Default: shorter lanes so the preview gets more vertical space.</summary>
    Compact,

    /// <summary>The original, taller lanes (bigger filmstrip and hit targets).</summary>
    Comfortable,
}

/// <summary>
/// Every vertical measurement the timeline lays out and draws with, in DIPs. The timeline
/// reads ALL of its lane heights, paddings and gaps from one instance so that the XAML row
/// sizes, the canvas drawing and the hit testing can never disagree after a density change.
/// </summary>
public sealed record TimelineLayoutMetrics
{
    public required TimelineDensity Density { get; init; }

    public required double RulerHeight { get; init; }

    /// <summary>Video band height while the base track is the only video track.</summary>
    public required double BaseVideoTrackHeight { get; init; }

    /// <summary>Video band height of every track once several tracks are peers.</summary>
    public required double OverlayVideoTrackHeight { get; init; }

    public required float BaseVideoTrackPadding { get; init; }
    public required float OverlayVideoTrackPadding { get; init; }

    public required double ZoomBandHeight { get; init; }
    public required float ZoomChipPadding { get; init; }

    public required double CursorBandHeight { get; init; }
    public required float CursorClickRailHeight { get; init; }

    /// <summary>Blank space between two adjacent video track groups.</summary>
    public required float TrackGroupGap { get; init; }

    public required double CameraRowHeight { get; init; }
    public required double TextRowHeight { get; init; }

    /// <summary>Height of the text lane while it holds no overlays (a slim "add text" strip).</summary>
    public required double EmptyTextRowHeight { get; init; }

    public required double AudioRowHeight { get; init; }
    public required double MicRowHeight { get; init; }
    public required double InsertedAudioSubRowHeight { get; init; }

    /// <summary>Vertical inset of blocks drawn in the camera and text lanes.</summary>
    public required float LaneBlockPadding { get; init; }

    public required float InsertedAudioPadding { get; init; }

    /// <summary>Height of a peer video track group (video + zoom + cursor bands).</summary>
    public double OverlayTrackGroupHeight => OverlayVideoTrackHeight + ZoomBandHeight + CursorBandHeight;

    /// <summary>Vertical distance from one peer group's top to the next one's.</summary>
    public double TrackRowPitch => OverlayTrackGroupHeight + TrackGroupGap;

    public static TimelineLayoutMetrics Compact { get; } = new()
    {
        Density = TimelineDensity.Compact,
        RulerHeight = 24,
        BaseVideoTrackHeight = 56,
        OverlayVideoTrackHeight = 40,
        BaseVideoTrackPadding = 6f,
        OverlayVideoTrackPadding = 5f,
        ZoomBandHeight = 22,
        ZoomChipPadding = 3f,
        CursorBandHeight = 14,
        CursorClickRailHeight = 5f,
        TrackGroupGap = 4f,
        CameraRowHeight = 32,
        TextRowHeight = 32,
        EmptyTextRowHeight = 18,
        AudioRowHeight = 28,
        MicRowHeight = 28,
        InsertedAudioSubRowHeight = 24,
        LaneBlockPadding = 4f,
        InsertedAudioPadding = 3f,
    };

    public static TimelineLayoutMetrics Comfortable { get; } = new()
    {
        Density = TimelineDensity.Comfortable,
        RulerHeight = 30,
        BaseVideoTrackHeight = 80,
        OverlayVideoTrackHeight = 44,
        BaseVideoTrackPadding = 14f,
        OverlayVideoTrackPadding = 6f,
        ZoomBandHeight = 28,
        ZoomChipPadding = 4f,
        CursorBandHeight = 20,
        CursorClickRailHeight = 7f,
        TrackGroupGap = 7f,
        CameraRowHeight = 44,
        TextRowHeight = 44,
        EmptyTextRowHeight = 44,
        AudioRowHeight = 40,
        MicRowHeight = 40,
        InsertedAudioSubRowHeight = 30,
        LaneBlockPadding = 6f,
        InsertedAudioPadding = 4f,
    };

    public static TimelineLayoutMetrics For(TimelineDensity density)
        => density == TimelineDensity.Comfortable ? Comfortable : Compact;

    /// <summary>
    /// Natural height of the whole timeline for a lone base track plus the given optional
    /// lanes. Used to reason about how much vertical space a density buys the preview.
    /// </summary>
    public double NaturalHeight(bool hasTextOverlays, bool hasCamera, bool hasSystemAudio, bool hasMic)
        => RulerHeight
           + BaseVideoTrackHeight + ZoomBandHeight + CursorBandHeight
           + (hasTextOverlays ? TextRowHeight : EmptyTextRowHeight)
           + (hasCamera ? CameraRowHeight : 0)
           + (hasSystemAudio ? AudioRowHeight : 0)
           + (hasMic ? MicRowHeight : 0);
}
