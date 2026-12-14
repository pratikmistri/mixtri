using Mixtri.Core.Timeline;

namespace Mixtri.Core.Settings;

/// <summary>
/// Persisted editor layout preferences (timeline density, preview/timeline split, properties
/// pane width), layered on <see cref="AppSettings"/>. The clamping math is pure and static so
/// it can be unit tested without the settings store.
/// </summary>
public sealed class EditorLayoutSettings
{
    public static EditorLayoutSettings Instance { get; } = new();

    private const string DensityKey = "Editor.TimelineDensity";
    private const string TimelineHeightKey = "Editor.TimelineHeight";
    private const string PropertiesWidthKey = "Editor.PropertiesPaneWidth";

    /// <summary>Smallest timeline the splitter allows: ruler plus one compact track group.</summary>
    public const double MinTimelineHeight = 110;

    /// <summary>Smallest preview the splitter (or a tall timeline) may leave behind.</summary>
    public const double MinPreviewHeight = 180;

    /// <summary>Largest share of the editor the timeline may take when it sizes itself.</summary>
    public const double MaxAutoTimelineFraction = 0.55;

    public const double MinPropertiesPaneWidth = 260;
    public const double MaxPropertiesPaneWidth = 480;
    public const double DefaultPropertiesPaneWidth = 300;

    private EditorLayoutSettings() { }

    public TimelineDensity Density
    {
        get
        {
            var raw = AppSettings.Instance.Get<string>(DensityKey, null!);
            return Enum.TryParse<TimelineDensity>(raw, ignoreCase: true, out var d) && Enum.IsDefined(d)
                ? d
                : TimelineDensity.Compact;
        }
        set => AppSettings.Instance.Set(DensityKey, value.ToString());
    }

    /// <summary>User-chosen timeline height in DIPs, or null when the timeline sizes itself.</summary>
    public double? TimelineHeight
    {
        get
        {
            double v = AppSettings.Instance.Get(TimelineHeightKey, 0.0);
            return v > 0 && double.IsFinite(v) ? v : null;
        }
        set => AppSettings.Instance.Set(TimelineHeightKey, value is > 0 ? value.Value : 0.0);
    }

    public double PropertiesPaneWidth
    {
        get => ClampPropertiesPaneWidth(AppSettings.Instance.Get(PropertiesWidthKey, DefaultPropertiesPaneWidth));
        set => AppSettings.Instance.Set(PropertiesWidthKey, ClampPropertiesPaneWidth(value));
    }

    /// <summary>
    /// Clamps a splitter-requested timeline height so the timeline keeps at least one usable
    /// track and the preview never collapses below <see cref="MinPreviewHeight"/>.
    /// </summary>
    /// <param name="requested">Height the user dragged to.</param>
    /// <param name="availableHeight">Space shared by preview and timeline (excludes fixed chrome).</param>
    public static double ClampTimelineHeight(double requested, double availableHeight)
    {
        if (!double.IsFinite(requested)) requested = MinTimelineHeight;
        double max = Math.Max(MinTimelineHeight, availableHeight - MinPreviewHeight);
        return Math.Clamp(requested, MinTimelineHeight, max);
    }

    /// <summary>
    /// Cap for a self-sizing timeline: it may grow with its lanes, but past this it scrolls
    /// rather than eating the preview.
    /// </summary>
    public static double MaxAutoTimelineHeight(double availableHeight)
        => Math.Max(MinTimelineHeight,
            Math.Min(availableHeight * MaxAutoTimelineFraction, availableHeight - MinPreviewHeight));

    public static double ClampPropertiesPaneWidth(double width)
        => double.IsFinite(width)
            ? Math.Clamp(width, MinPropertiesPaneWidth, MaxPropertiesPaneWidth)
            : DefaultPropertiesPaneWidth;
}
