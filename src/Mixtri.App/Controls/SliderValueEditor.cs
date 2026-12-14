using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Globalization.NumberFormatting;

namespace Mixtri_App.Controls;

/// <summary>
/// Gives every labelled property-pane <see cref="Slider"/> an inline numeric field on its
/// header row (label left, value right), Premiere/After Effects style: the value is always
/// visible, and typing an exact number is one click instead of nudging the thumb.
/// </summary>
/// <remarks>
/// Applied once to the whole pane rather than per slider in XAML, so every current and
/// future labelled slider gets the same behaviour. The field drives the slider's Value, so
/// the existing ValueChanged handlers (debounces, undo merging) stay the only edit path.
/// </remarks>
public static class SliderValueEditor
{
    public static void AttachAll(DependencyObject root)
    {
        foreach (var slider in Descendants(root).OfType<Slider>())
        {
            if (slider.Header is string label && !string.IsNullOrWhiteSpace(label))
                Attach(slider, label);
        }
    }

    private static void Attach(Slider slider, string label)
    {
        int digits = FractionDigitsFor(slider.StepFrequency);

        var labelText = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["PropertyLabelStyle"],
        };

        var field = new NumberBox
        {
            Width = 64,
            MinHeight = 0,
            Padding = new Thickness(6, 2, 6, 2),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden,
            Minimum = slider.Minimum,
            Maximum = slider.Maximum,
            SmallChange = slider.StepFrequency > 0 ? slider.StepFrequency : 1,
            LargeChange = (slider.Maximum - slider.Minimum) / 10,
            NumberFormatter = new DecimalFormatter { FractionDigits = digits, IntegerDigits = 1 },
            Value = Math.Round(slider.Value, digits),
        };
        field.Resources["TextControlThemeMinHeight"] = 24.0;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(field, label + " value");
        ToolTipService.SetToolTip(field, $"Type an exact {label.ToLowerInvariant()}");

        var header = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, -4) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(labelText);
        Grid.SetColumn(field, 1);
        header.Children.Add(field);

        slider.HeaderTemplate = null;
        slider.Header = header;
        slider.HorizontalContentAlignment = HorizontalAlignment.Stretch;

        bool syncing = false;
        slider.ValueChanged += (_, e) =>
        {
            if (syncing) return;
            syncing = true;
            try { field.Value = Math.Round(e.NewValue, digits); }
            finally { syncing = false; }
        };
        field.ValueChanged += (_, e) =>
        {
            if (syncing || double.IsNaN(e.NewValue)) return;
            syncing = true;
            try { slider.Value = Math.Clamp(e.NewValue, slider.Minimum, slider.Maximum); }
            finally { syncing = false; }
        };

        // Ranges are adjusted at runtime (e.g. text-slide timing is capped to the slide's
        // duration), so the field follows them.
        slider.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.RangeBase.MaximumProperty,
            (_, _) => field.Maximum = slider.Maximum);
        slider.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Primitives.RangeBase.MinimumProperty,
            (_, _) => field.Minimum = slider.Minimum);
    }

    internal static int FractionDigitsFor(double step)
    {
        if (step <= 0 || step >= 1) return 0;
        int digits = 0;
        while (digits < 3 && Math.Abs(step * Math.Pow(10, digits) - Math.Round(step * Math.Pow(10, digits))) > 1e-9)
            digits++;
        return digits;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        // Logical walk through panels/content (the panes are not necessarily realised in the
        // visual tree yet when this runs at construction).
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            switch (node)
            {
                case Panel panel:
                    foreach (var child in panel.Children) stack.Push(child);
                    break;
                case Border border when border.Child is not null:
                    stack.Push(border.Child);
                    break;
                case UserControl user when user.Content is not null:
                    stack.Push(user.Content);
                    break;
                case ScrollViewer scroll when scroll.Content is DependencyObject content:
                    stack.Push(content);
                    break;
                case ContentControl control when control.Content is DependencyObject content:
                    stack.Push(content);
                    break;
            }
        }
    }
}
