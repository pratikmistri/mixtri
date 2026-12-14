using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mixtri.Core.Timeline;
using Mixtri_App.Helpers;

namespace Mixtri_App.Pages;

/// <summary>
/// The Clip section of the Scene pane: speed and audio for the selected video clip, which
/// previously were reachable only from the clip's right-click menu.
/// </summary>
public sealed partial class EditorPage
{
    private bool _suppressClipEvents;

    private void WireClipSection()
    {
        var scene = PropertiesPanel.Scene;
        scene.ClipSpeedSegmented.SelectionChanged += ClipSpeed_SelectionChanged;
        scene.ClipAudioToggle.Toggled += ClipAudio_Toggled;
        // Undo/redo resync happens in OnUndoRedoStateChanged, which is re-subscribed to each
        // new UndoRedoManager when a project is opened.
    }

    /// <summary>Shows the Clip section for the selected video clip (hidden otherwise).</summary>
    private void SyncClipSection()
    {
        var scene = PropertiesPanel.Scene;
        var clip = SelectedVideoSegment;
        scene.ClipSection.Visibility = clip is null ? Visibility.Collapsed : Visibility.Visible;
        if (clip is null) return;

        using (SuppressScope.Enter(ref _suppressClipEvents))
        {
            double speed = clip.SpeedFactor > 0 ? clip.SpeedFactor : 1.0;
            scene.ClipSpeedSegmented.SelectedItem = scene.ClipSpeedSegmented.Items
                .OfType<FrameworkElement>()
                .FirstOrDefault(i => double.TryParse(i.Tag as string, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var s) && Math.Abs(s - speed) < 0.01);

            bool detached = ReattachSegmentAudioOperation.HasDetachedAudio(ViewModel.Model, clip.Id);
            scene.ClipAudioToggle.IsEnabled = !detached;
            scene.ClipAudioToggle.IsOn = !detached && clip.AudioMode != SegmentAudioMode.Muted;
            scene.ClipAudioDetachedHint.Visibility = detached ? Visibility.Visible : Visibility.Collapsed;
            scene.ClipSection.Summary = $"{speed:0.##}×{(clip.AudioMode == SegmentAudioMode.Muted ? " · muted" : "")}";
        }
    }

    private void ClipSpeed_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressClipEvents || SelectedVideoSegment is not { } clip) return;
        if (PropertiesPanel.Scene.ClipSpeedSegmented.SelectedItem is not FrameworkElement { Tag: string tag }) return;
        if (!double.TryParse(tag, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var speed)) return;
        if (Math.Abs((clip.SpeedFactor > 0 ? clip.SpeedFactor : 1.0) - speed) < 0.001) return;

        OnSegmentSpeedChangeRequested(this, (clip.Id, speed));
        SyncClipSection();
    }

    private void ClipAudio_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressClipEvents || SelectedVideoSegment is not { } clip) return;
        var mode = PropertiesPanel.Scene.ClipAudioToggle.IsOn ? SegmentAudioMode.TimeStretch : SegmentAudioMode.Muted;
        if (clip.AudioMode == mode) return;
        OnSegmentAudioModeChangeRequested(this, (clip.Id, mode));
        SyncClipSection();
    }
}
