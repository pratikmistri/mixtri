namespace Mixtri.Core.Timeline;

/// <summary>
/// "Paste attributes" for text: copies a text item's LOOK (typography, colours, background,
/// placement, animation) onto other items of the same kind, keeping each target's identity,
/// timing and words. Shared by Copy/Paste Style and "Apply to all".
/// </summary>
public static class TextStyleTransfer
{
    /// <summary>Copies every style field of <paramref name="from"/> onto <paramref name="to"/>.</summary>
    public static void CopyOverlayStyle(TextOverlaySegment from, TextOverlaySegment to)
    {
        to.Animation = from.Animation;
        to.Anchor = from.Anchor;
        to.X = from.X;
        to.Y = from.Y;
        to.WidthFraction = from.WidthFraction;
        to.HeightFraction = from.HeightFraction;
        to.MarginFraction = from.MarginFraction;
        to.FontFamily = from.FontFamily;
        to.FontSize = from.FontSize;
        to.IsBold = from.IsBold;
        to.IsItalic = from.IsItalic;
        to.TextColor = from.TextColor;
        to.TextAlignment = from.TextAlignment;
        to.Background = from.Background;
        to.BackgroundColor = from.BackgroundColor;
        to.BackgroundOpacity = from.BackgroundOpacity;
        to.CornerRadius = from.CornerRadius;
        to.PaddingScale = from.PaddingScale;
        to.BlurAmount = from.BlurAmount;
        to.BlurTintOpacity = from.BlurTintOpacity;
        to.ScrimDirection = from.ScrimDirection;
        to.ScrimStrength = from.ScrimStrength;
        to.OutlineWidth = from.OutlineWidth;
        to.OutlineColor = from.OutlineColor;
        to.ShadowStrength = from.ShadowStrength;
        to.AccentColor = from.AccentColor;
        to.AccentThickness = from.AccentThickness;
        to.AccentSide = from.AccentSide;
    }

    /// <summary>Copies every style field of <paramref name="from"/> onto <paramref name="to"/>.</summary>
    /// <remarks>The text window (in/out timing) is per-slide timing, not style, so it stays.</remarks>
    public static void CopySlideStyle(TextSlideSegment from, TextSlideSegment to)
    {
        to.AppearancePresetId = from.AppearancePresetId;
        to.Uppercase = from.Uppercase;
        to.GradientMotion = from.GradientMotion;
        to.FontFamily = from.FontFamily;
        to.FontSize = from.FontSize;
        to.IsBold = from.IsBold;
        to.IsItalic = from.IsItalic;
        to.TextColor = from.TextColor;
        to.TextAlignment = from.TextAlignment;
        to.TextX = from.TextX;
        to.TextY = from.TextY;
        to.BackgroundType = from.BackgroundType;
        to.BackgroundColor = from.BackgroundColor;
        to.GradientEndColor = from.GradientEndColor;
        to.GradientAngle = from.GradientAngle;
        to.BackgroundImagePath = from.BackgroundImagePath;
        to.Animation = from.Animation;
    }
}

/// <summary>
/// Applies one text overlay's style to a set of overlays as a single undoable edit.
/// </summary>
public sealed class ApplyTextOverlayStyleOperation : IEditOperation
{
    private readonly TextOverlaySegment _source;
    private readonly IReadOnlyList<string> _targetIds;
    private readonly List<(int Index, TextOverlaySegment Previous)> _previous = [];
    private bool _changed;

    public ApplyTextOverlayStyleOperation(TextOverlaySegment source, IEnumerable<string> targetIds, string? description = null)
    {
        // Snapshot the source so later edits to it cannot change what a redo pastes.
        _source = (source ?? throw new ArgumentNullException(nameof(source))) with { };
        _targetIds = targetIds.ToList();
        Description = description ?? "Paste Text Style";
    }

    public string Description { get; }

    public bool ChangedModel => _changed;

    public void Execute(TimelineModel model)
    {
        _previous.Clear();
        for (int i = 0; i < model.TextOverlays.Count; i++)
        {
            var overlay = model.TextOverlays[i];
            if (!_targetIds.Contains(overlay.Id)) continue;
            _previous.Add((i, overlay with { }));
            TextStyleTransfer.CopyOverlayStyle(_source, overlay);
        }
        _changed = _previous.Count > 0;
    }

    public void Undo(TimelineModel model)
    {
        // Restore only the LOOK onto the live object. Swapping in the snapshot instance would
        // break the identity other history entries hold (an insert's undo removes by
        // reference) and would roll back text/timing edited after the paste.
        foreach (var (_, previous) in _previous)
        {
            if (model.TextOverlays.FirstOrDefault(o => o.Id == previous.Id) is { } live)
                TextStyleTransfer.CopyOverlayStyle(previous, live);
        }
    }
}

/// <summary>
/// Applies one text slide's style to a set of slides as a single undoable edit.
/// </summary>
public sealed class ApplyTextSlideStyleOperation : IEditOperation
{
    private readonly TextSlideSegment _source;
    private readonly IReadOnlyList<string> _targetIds;
    private readonly List<TextSlideSegment> _previous = [];
    private bool _changed;

    public ApplyTextSlideStyleOperation(TextSlideSegment source, IEnumerable<string> targetIds, string? description = null)
    {
        _source = (source ?? throw new ArgumentNullException(nameof(source))) with { };
        _targetIds = targetIds.ToList();
        Description = description ?? "Paste Text Slide Style";
    }

    public string Description { get; }

    public bool ChangedModel => _changed;

    public void Execute(TimelineModel model)
    {
        _previous.Clear();
        foreach (var slide in model.Segments.OfType<TextSlideSegment>())
        {
            if (!_targetIds.Contains(slide.Id)) continue;
            _previous.Add(slide with { });
            TextStyleTransfer.CopySlideStyle(_source, slide);
        }
        _changed = _previous.Count > 0;
    }

    public void Undo(TimelineModel model)
    {
        // See ApplyTextOverlayStyleOperation.Undo: restore the look in place, keep identity.
        foreach (var previous in _previous)
        {
            if (model.Segments.OfType<TextSlideSegment>().FirstOrDefault(s => s.Id == previous.Id) is { } live)
                TextStyleTransfer.CopySlideStyle(previous, live);
        }
    }
}
