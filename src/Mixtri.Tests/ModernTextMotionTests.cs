using System.Numerics;
using System.Text.Json;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Mixtri.Core.Processing;
using Mixtri.Core.Projects;
using Mixtri.Core.Timeline;
using Windows.Foundation;
using Windows.UI;

namespace Mixtri.Tests;

[TestClass]
public sealed class ModernTextMotionTests
{
    private const int Width = 480;
    private const int Height = 240;
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Transparent = Color.FromArgb(0, 0, 0, 0);

    [TestMethod]
    [DataRow(TextSlideAnimation.WordReveal, TransitionType.FocusDissolve)]
    [DataRow(TextSlideAnimation.LineReveal, TransitionType.LiftDissolve)]
    [DataRow(TextSlideAnimation.SoftFocus, TransitionType.CrossFade)]
    public void ModernMotion_RoundTripsThroughProjectSerialization(
        TextSlideAnimation animation, TransitionType transition)
    {
        TimelineSegment slide = new TextSlideSegment
        {
            Animation = animation,
            InTransition = new TransitionConfig { Type = transition },
            TextInDuration = TimeSpan.FromSeconds(0.7),
        };
        string json = JsonSerializer.Serialize(slide, MixtriPackage.JsonOptions);
        var restored = JsonSerializer.Deserialize<TimelineSegment>(json, MixtriPackage.JsonOptions);
        Assert.IsInstanceOfType<TextSlideSegment>(restored);
        var title = (TextSlideSegment)restored;
        Assert.AreEqual(animation, title.Animation);
        Assert.AreEqual(transition, title.InTransition?.Type);
        Assert.AreEqual(TimeSpan.FromSeconds(0.7), title.TextInDuration);
    }

    [TestMethod]
    public void LegacyProjectWithoutAnimation_KeepsHistoricalDefaults()
    {
        var slide = JsonSerializer.Deserialize<TextSlideSegment>("{\"Text\":\"Legacy\"}", MixtriPackage.JsonOptions);
        Assert.IsNotNull(slide);
        Assert.AreEqual(TextSlideAnimation.ZoomBlurIn, slide.Animation);
        Assert.IsNull(slide.InTransition);
        Assert.IsNull(slide.TextInDuration);
        Assert.IsNull(slide.TextOutDuration);
    }

    [TestMethod]
    public void Reveal_StaggersEntranceThenSettlesWithoutOvershoot()
    {
        var first = AnimatedTextEngine.ComputeRevealState(0.25, 0, 0, 4);
        var last = AnimatedTextEngine.ComputeRevealState(0.25, 0, 3, 4);
        Assert.IsTrue(first.Opacity > 0);
        Assert.AreEqual(0, last.Opacity);
        Assert.IsTrue(first.OffsetEm < last.OffsetEm);
        double previous = 0.72;
        for (int step = 0; step <= 100; step++)
        {
            var state = AnimatedTextEngine.ComputeRevealState(step / 100.0, 0, 3, 4);
            Assert.IsTrue(state.OffsetEm >= 0 && state.OffsetEm <= previous + 1e-6);
            previous = state.OffsetEm;
        }
        Assert.AreEqual((0f, 1.0), AnimatedTextEngine.ComputeRevealState(1, 0, 3, 4));
        Assert.AreEqual(0, AnimatedTextEngine.ComputeRevealState(1, 1, 3, 4).Opacity);
    }

    [TestMethod]
    public void SoftFocus_IsRestrainedAndScalesBlurWithResolution()
    {
        var start = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SoftFocus, 0, 0, 1920, 1080);
        var middle = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SoftFocus, 1, 0, 1920, 1080);
        var end = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SoftFocus, 1, 1, 1920, 1080);
        Assert.AreEqual(0.975f, start.Scale, 1e-6);
        Assert.AreEqual((1f, 0f, 0f, 0f, 1.0), middle);
        Assert.AreEqual(0, start.Opacity);
        Assert.AreEqual(0, end.Opacity);
        var large = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SoftFocus, 0, 0, 3840, 2160);
        Assert.AreEqual(start.Blur * 2, large.Blur, 1e-6);
    }

    [TestMethod]
    [DataRow(TextSlideAnimation.WordReveal)]
    [DataRow(TextSlideAnimation.LineReveal)]
    [DataRow(TextSlideAnimation.SoftFocus)]
    public void Render_EndpointsHiddenAndHoldMatchesShapedText(TextSlideAnimation animation)
    {
        using var device = new CanvasDevice(forceSoftwareRenderer: true);
        using var engine = new AnimatedTextEngine(device);
        using var format = Format();
        const string text = "office cafe\u0301 \U0001F680\n\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645";
        using var start = Draw(device, engine, format, text, animation, 0);
        using var end = Draw(device, engine, format, text, animation, 1);
        Assert.IsTrue(start.GetPixelColors().All(c => c.A == 0));
        Assert.IsTrue(end.GetPixelColors().All(c => c.A == 0));
        using var hold = Draw(device, engine, format, text, animation, 0.5);
        using var baseline = Draw(device, engine, format, text, TextSlideAnimation.None, 0.5);
        Assert.IsTrue(hold.GetPixelColors().Any(c => c.A > 0));
        CollectionAssert.AreEqual(baseline.GetPixelBytes(), hold.GetPixelBytes(),
            "The resting frame must keep DirectWrite shaping and placement unchanged.");
        using var mid = Draw(device, engine, format, text, animation, 0.08);
        Assert.IsTrue(mid.GetPixelColors().Any(c => c.A > 0));
        using var repeat = Draw(device, engine, format, text, animation, 0.08);
        CollectionAssert.AreEqual(mid.GetPixelBytes(), repeat.GetPixelBytes(),
            "Seeking backwards must produce the same frame as the original render.");
    }

    [TestMethod]
    [DataRow(TextSlideAnimation.WordReveal)]
    [DataRow(TextSlideAnimation.LineReveal)]
    public void Reveal_MultilineEntranceDoesNotLeakOtherLines(TextSlideAnimation animation)
    {
        using var device = new CanvasDevice(forceSoftwareRenderer: true);
        using var engine = new AnimatedTextEngine(device);
        using var format = Format();
        using var frame = Draw(device, engine, format, "First\nSecond", animation, 0.04);
        using var layout = new CanvasTextLayout(device, "First\nSecond", format, Width - 40, Height - 40);
        var second = layout.GetCharacterRegions(6, 6)[0].LayoutBounds;
        var colors = frame.GetPixelColors(20 + (int)second.X, 20 + (int)second.Y,
            Math.Max(1, (int)second.Width), Math.Max(1, (int)second.Height));
        Assert.IsTrue(colors.All(c => c.A == 0), "The delayed line must not show pixels from the first line.");
        Assert.IsTrue(frame.GetPixelColors().Any(c => c.A > 0));
    }

    [TestMethod]
    [DataRow(TextSlideAnimation.WordReveal)]
    [DataRow(TextSlideAnimation.LineReveal)]
    public void Reveal_SettlingDoesNotClipItalicOverhangsOrBidirectionalRuns(TextSlideAnimation animation)
    {
        using var device = new CanvasDevice(forceSoftwareRenderer: true);
        using var engine = new AnimatedTextEngine(device);
        using var format = Format();
        format.FontStyle = Windows.UI.Text.FontStyle.Italic;
        const string text = "fly office\n\u0645\u0631\u062D\u0628\u0627 world";
        using var settled = Draw(device, engine, format, text, animation, 0.5);
        using var almostSettled = Draw(device, engine, format, text, animation, (0.6 - 1e-6) / 3);
        var expected = settled.GetPixelColors();
        var actual = almostSettled.GetPixelColors();
        long difference = 0;
        long ink = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            difference += Math.Abs(expected[i].A - actual[i].A);
            ink += expected[i].A;
        }
        Assert.IsTrue(ink > 0 && difference < ink * 0.01,
            "The last reveal frame must converge to the fully shaped hold without clipped edges.");
    }

    [TestMethod]
    [DataRow(TextSlideAnimation.WordReveal)]
    [DataRow(TextSlideAnimation.LineReveal)]
    [DataRow(TextSlideAnimation.SoftFocus)]
    public void Render_RespectsExplicitWindowAndRestoresTransform(TextSlideAnimation animation)
    {
        using var device = new CanvasDevice(forceSoftwareRenderer: true);
        using var engine = new AnimatedTextEngine(device);
        using var format = Format();
        var window = new TextAnimationWindow(1, 0.6, 2, 0.3);
        foreach (double progress in new[] { 0.1, 0.8 })
        {
            using var hidden = Draw(device, engine, format, "Window", animation, progress, window);
            Assert.IsTrue(hidden.GetPixelColors().All(c => c.A == 0));
        }
        using var target = new CanvasRenderTarget(device, Width, Height, 96);
        using var ds = target.CreateDrawingSession();
        var transform = Matrix3x2.CreateTranslation(7, 11);
        ds.Transform = transform;
        engine.DrawAnimatedText(ds, "Motion", format, new Rect(20, 20, 440, 200),
            White, animation, 0.08, Width, Height, 40, 3);
        Assert.AreEqual(transform, ds.Transform);
    }

    [TestMethod]
    public void Spring_SettlesExactlyWithRestrainedOvershoot()
    {
        Assert.AreEqual(0, AnimatedTextEngine.Spring(0), 1e-9);
        Assert.AreEqual(1, AnimatedTextEngine.Spring(1), 1e-9);
        Assert.AreEqual(1, AnimatedTextEngine.ExpoOut(1), 1e-9);
        double peak = Enumerable.Range(0, 1001).Max(i => AnimatedTextEngine.Spring(i / 1000.0));
        Assert.IsTrue(peak < 1.06, $"Spring overshoot {peak} reads as a bounce, not a settle.");
    }

    [TestMethod]
    [DataRow(TextSlideAnimation.CascadeFadeUp)]
    [DataRow(TextSlideAnimation.CascadePop)]
    [DataRow(TextSlideAnimation.TrackingIn)]
    [DataRow(TextSlideAnimation.RotateIn)]
    [DataRow(TextSlideAnimation.BounceIn)]
    public void PerCharacter_RestsAtIdentity(TextSlideAnimation animation)
    {
        for (int index = 0; index < 6; index++)
        {
            var p = AnimatedTextEngine.ComputeCharParams(animation, 1, 0, 2, index / 5.0, index, 40, 30);
            Assert.AreEqual(0f, p.Dx, 1e-3);
            Assert.AreEqual(0f, p.Dy, 1e-3);
            Assert.AreEqual(1f, p.Scale, 1e-3);
            Assert.AreEqual(0f, p.Angle, 1e-3);
            Assert.AreEqual(1, p.Opacity, 1e-3);
        }
    }

    [TestMethod]
    public void WholeText_SlidesTravelShortDistancesWithAxisAlignedMotionBlur()
    {
        var hd = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SlideUp, 0, 0, 1920, 1080);
        var uhd = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.SlideUp, 0, 0, 3840, 2160);
        Assert.IsTrue(Math.Abs(hd.Ty) <= 1080 * 0.05, "Slides should drift, not fly across the frame.");
        Assert.AreEqual(hd.Ty * 2, uhd.Ty, 1e-3);
        Assert.AreEqual((float)(Math.PI / 2), AnimatedTextEngine.MotionBlurAngle(TextSlideAnimation.SlideUp));
        Assert.AreEqual(0f, AnimatedTextEngine.MotionBlurAngle(TextSlideAnimation.SlideLeft));
        Assert.IsNull(AnimatedTextEngine.MotionBlurAngle(TextSlideAnimation.ScalePop));
        var rest = AnimatedTextEngine.ComputeWholeState(TextSlideAnimation.ScalePop, 1, 0, 1920, 1080);
        Assert.AreEqual(1f, rest.Scale, 1e-6);
        Assert.AreEqual(0f, rest.Blur, 1e-6);
    }

    private static CanvasTextFormat Format() => new()
    {
        FontFamily = "Segoe UI",
        FontSize = 40,
        HorizontalAlignment = CanvasHorizontalAlignment.Center,
        VerticalAlignment = CanvasVerticalAlignment.Center,
        WordWrapping = CanvasWordWrapping.WholeWord,
    };

    private static CanvasRenderTarget Draw(CanvasDevice device, AnimatedTextEngine engine,
        CanvasTextFormat format, string text, TextSlideAnimation animation, double progress,
        TextAnimationWindow? window = null)
    {
        var target = new CanvasRenderTarget(device, Width, Height, 96);
        try
        {
            using var ds = target.CreateDrawingSession();
            ds.Clear(Transparent);
            engine.DrawAnimatedText(ds, text, format, new Rect(20, 20, Width - 40, Height - 40),
                White, animation, progress, Width, Height, format.FontSize, 3, window);
            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }
}
