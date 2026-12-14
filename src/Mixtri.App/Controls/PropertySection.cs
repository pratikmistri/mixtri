using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Mixtri.Core.Settings;

namespace Mixtri_App.Controls;

/// <summary>
/// A collapsible group in a property pane: a one-line header (chevron + title + optional
/// summary) over its controls. Collapsing the groups a user doesn't need keeps the ones
/// they do above the fold instead of one long scroll; the state is remembered per
/// <see cref="SettingsKey"/> across selections and sessions.
/// </summary>
public sealed partial class PropertySection : ContentControl
{
    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(PropertySection),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SummaryProperty =
        DependencyProperty.Register(nameof(Summary), typeof(string), typeof(PropertySection),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsExpandedProperty =
        DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(PropertySection),
            new PropertyMetadata(true, (d, _) => ((PropertySection)d).ApplyExpandedState()));

    private Button? _headerButton;
    private FrameworkElement? _contentHost;
    private FrameworkElement? _chevron;
    private bool _restored;

    public PropertySection()
    {
        Loaded += (_, _) => RestoreExpandedState();
    }

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    /// <summary>Short value shown on the header while collapsed (e.g. "Solid · 55%").</summary>
    public string Summary
    {
        get => (string)GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    /// <summary>Key under which the expanded state is persisted; empty = not persisted.</summary>
    public string SettingsKey { get; set; } = string.Empty;

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_headerButton is not null)
            _headerButton.Click -= HeaderButton_Click;

        _headerButton = GetTemplateChild("HeaderButton") as Button;
        _contentHost = GetTemplateChild("ContentHost") as FrameworkElement;
        _chevron = GetTemplateChild("Chevron") as FrameworkElement;

        if (_headerButton is not null)
            _headerButton.Click += HeaderButton_Click;

        RestoreExpandedState();
        ApplyExpandedState();
    }

    private void RestoreExpandedState()
    {
        if (_restored || string.IsNullOrEmpty(SettingsKey)) return;
        _restored = true;
        IsExpanded = AppSettings.Instance.Get(StorageKey, IsExpanded);
    }

    private string StorageKey => "Editor.Section." + SettingsKey;

    private void HeaderButton_Click(object sender, RoutedEventArgs e)
    {
        IsExpanded = !IsExpanded;
        if (!string.IsNullOrEmpty(SettingsKey))
            AppSettings.Instance.Set(StorageKey, IsExpanded);
    }

    private void ApplyExpandedState()
    {
        if (_contentHost is not null)
            _contentHost.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_chevron is not null)
            _chevron.RenderTransform = new Microsoft.UI.Xaml.Media.RotateTransform { Angle = IsExpanded ? 90 : 0 };
        if (_headerButton is not null)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(
                _headerButton, $"{Header}, {(IsExpanded ? "expanded" : "collapsed")}");
    }
}
