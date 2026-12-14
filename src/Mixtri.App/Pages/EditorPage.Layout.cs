using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Mixtri.Core.Settings;
using Mixtri.Core.Timeline;
using Mixtri_App.Controls;

namespace Mixtri_App.Pages;

/// <summary>
/// Editor chrome layout: the preview/timeline splitter, timeline density and the timeline
/// zoom buttons. Playback stays on the preview's own hover controls (no duplicate transport).
/// </summary>
public sealed partial class EditorPage
{
    private bool _splitterDragging;
    private double _splitterStartY;
    private double _splitterStartHeight;

    /// <summary>Called once from the constructor, after InitializeComponent.</summary>
    private void InitializeEditorLayout()
    {
        var layout = EditorLayoutSettings.Instance;
        Timeline.Density = layout.Density;
        using (Mixtri_App.Helpers.SuppressScope.Enter(ref _suppressDensityToggle))
            TimelineDensityToggle.IsChecked = layout.Density == TimelineDensity.Comfortable;

        if (layout.TimelineHeight is { } h)
            Timeline.Height = h;

        PropertiesPanel.PaneWidth = layout.PropertiesPaneWidth;
        PropertiesPanel.PaneWidthCommitted += (_, width) => EditorLayoutSettings.Instance.PropertiesPaneWidth = width;

        RegisterProShortcuts();
        WireClipSection();
        Timeline.ClipboardCommandRequested += (_, command) =>
        {
            switch (command)
            {
                case Controls.TimelineControl.ClipboardCommand.Cut: CutSelection(); break;
                case Controls.TimelineControl.ClipboardCommand.Copy: CopySelection(); break;
                case Controls.TimelineControl.ClipboardCommand.Paste: PasteAtPlayhead(); break;
                case Controls.TimelineControl.ClipboardCommand.Duplicate: DuplicateSelection(); break;
            }
        };
        PropertiesPanel.RegisterApplyToAll(PropertyPaneKind.TextOverlay,
            "Apply this overlay's style to every text overlay",
            () => ApplyOverlayStyleToAll_Click(this, new RoutedEventArgs()));
        PropertiesPanel.RegisterApplyToAll(PropertyPaneKind.TextSlide,
            "Apply this slide's style to every text slide",
            () => ApplySlideStyleToAll_Click(this, new RoutedEventArgs()));
        PropertiesPanel.RegisterApplyToAll(PropertyPaneKind.Transition,
            "Apply this type, duration and easing to every boundary",
            () => ApplyTransitionToAllButton_Click(this, new RoutedEventArgs()));
        PropertiesPanel.TextSlide.SlideResetStyleButton.Click += SlideResetStyle_Click;
    }

    // ── Splitter ──

    /// <summary>Vertical space shared by the preview and the timeline.</summary>
    private double SharedPreviewTimelineHeight()
        => EditorRootGrid.ActualHeight
           - EditorInfoBar.ActualHeight
           - TimelineSplitter.ActualHeight
           - EditorToolbar.ActualHeight;

    private void EditorRootGrid_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyTimelineHeightLimits();

    /// <summary>
    /// Re-applies the timeline's limits for the current window size: a self-sizing timeline
    /// is capped so extra lanes scroll instead of collapsing the preview, and a
    /// user-sized one is re-clamped (without persisting) so a smaller window still keeps
    /// a usable preview.
    /// </summary>
    private void ApplyTimelineHeightLimits()
    {
        double shared = SharedPreviewTimelineHeight();
        if (shared <= 0) return;

        if (double.IsNaN(Timeline.Height))
        {
            Timeline.MaxHeight = EditorLayoutSettings.MaxAutoTimelineHeight(shared);
        }
        else
        {
            Timeline.MaxHeight = double.PositiveInfinity;
            double stored = EditorLayoutSettings.Instance.TimelineHeight ?? Timeline.Height;
            Timeline.Height = EditorLayoutSettings.ClampTimelineHeight(stored, shared);
        }
    }

    private void TimelineSplitter_PointerEntered(object sender, PointerRoutedEventArgs e)
        => TimelineSplitterPill.Opacity = 1;

    private void TimelineSplitter_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging)
            TimelineSplitterPill.Opacity = 0.35;
    }

    private void TimelineSplitter_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(TimelineSplitter).Properties.IsLeftButtonPressed) return;
        _splitterDragging = TimelineSplitter.CapturePointer(e.Pointer);
        if (!_splitterDragging) return;

        _splitterStartY = e.GetCurrentPoint(EditorRootGrid).Position.Y;
        _splitterStartHeight = Timeline.ActualHeight;
        Timeline.MaxHeight = double.PositiveInfinity;
        e.Handled = true;
    }

    private void TimelineSplitter_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging) return;
        double y = e.GetCurrentPoint(EditorRootGrid).Position.Y;
        // Dragging UP grows the timeline.
        double requested = _splitterStartHeight - (y - _splitterStartY);
        Timeline.Height = EditorLayoutSettings.ClampTimelineHeight(requested, SharedPreviewTimelineHeight());
        e.Handled = true;
    }

    private void TimelineSplitter_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging) return;
        TimelineSplitter.ReleasePointerCapture(e.Pointer);
        EndSplitterDrag();
        e.Handled = true;
    }

    private void TimelineSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_splitterDragging)
            EndSplitterDrag();
    }

    private void EndSplitterDrag()
    {
        _splitterDragging = false;
        TimelineSplitterPill.Opacity = 0.35;
        if (!double.IsNaN(Timeline.Height))
            EditorLayoutSettings.Instance.TimelineHeight = Timeline.Height;

        // A press without a drag leaves the timeline self-sizing; its cap was lifted on
        // press and must come back, or extra lanes would squeeze the preview again.
        ApplyTimelineHeightLimits();
    }

    private void TimelineSplitter_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Back to the self-sizing timeline.
        Timeline.Height = double.NaN;
        EditorLayoutSettings.Instance.TimelineHeight = null;
        ApplyTimelineHeightLimits();
        e.Handled = true;
    }

    // ── Density ──

    private void TimelineDensityToggle_Changed(object sender, RoutedEventArgs e)
    {
        // Checked/Unchecked rather than Click so keyboard, mouse AND assistive-tech toggles
        // (UIA Toggle raises no Click) all take effect.
        if (_suppressDensityToggle || TimelineDensityToggle is null || Timeline is null) return;

        var density = TimelineDensityToggle.IsChecked == true ? TimelineDensity.Comfortable : TimelineDensity.Compact;
        Timeline.Density = density;

        // The timeline refuses a density change mid-gesture; keep the toggle honest.
        if (Timeline.Density != density)
        {
            using (Mixtri_App.Helpers.SuppressScope.Enter(ref _suppressDensityToggle))
                TimelineDensityToggle.IsChecked = Timeline.Density == TimelineDensity.Comfortable;
        }
        EditorLayoutSettings.Instance.Density = Timeline.Density;
    }

    private bool _suppressDensityToggle;

    // ── Transport (keyboard only; the preview's hover chrome is the visible transport) ──

    private void TogglePlayback()
    {
        if (Preview.IsPlaying)
            Preview.Pause();
        else
            Preview.Play();
    }

    // ── Timeline zoom ──

    private void TimelineZoomIn_Click(object sender, RoutedEventArgs e) => Timeline.ZoomStep(zoomIn: true);

    private void TimelineZoomOut_Click(object sender, RoutedEventArgs e) => Timeline.ZoomStep(zoomIn: false);

    private void TimelineZoomToFit_Click(object sender, RoutedEventArgs e) => Timeline.ZoomToFit();
}
