using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Mixtri.Core.Timeline;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Text;

namespace Mixtri.Core.Processing;

/// <summary>
/// Text-slide-local window that controls when the text itself appears and disappears, while
/// leaving slide background motion tied to the full segment duration.
/// </summary>
public readonly record struct TextAnimationWindow(
    double InStartSeconds,
    double InDurationSeconds,
    double OutEndSeconds,
    double OutDurationSeconds)
{
    /// <summary>
    /// Legacy whole-slide timing: the text starts at segment time zero, ends at the segment
    /// end, and uses the historical constant 0.6s ramps clamped to 45% of the duration.
    /// </summary>
    public static TextAnimationWindow Auto(double durationSeconds)
    {
        double dur = Math.Max(0.001, durationSeconds);
        double ramp = Math.Min(0.6, dur * 0.45);
        return new TextAnimationWindow(0, ramp, dur, ramp);
    }

    /// <summary>
    /// Converts a slide's defensively-clamped persisted window into renderer seconds so all
    /// preview/export callers share the model's on-disk compatibility rules.
    /// </summary>
    public static TextAnimationWindow FromSlide(TextSlideSegment slide)
    {
        ArgumentNullException.ThrowIfNull(slide);

        return new TextAnimationWindow(
            slide.ResolveTextInStart().TotalSeconds,
            slide.ResolveTextInDuration().TotalSeconds,
            slide.ResolveTextOutEnd().TotalSeconds,
            slide.ResolveTextOutDuration().TotalSeconds);
    }
}

/// <summary>
/// The shared cinematic / After-Effects-style text animation engine used by every
/// renderer that draws animated <see cref="TextSlideAnimation"/> text: full-screen
/// text slides via <see cref="TextSlideRenderer"/>, and text drawn on top of the
/// video via <see cref="TextOverlayRenderer"/>. Every animation has a matching IN
/// (entrance) at the start and OUT (exit) at the end, driven by normalized
/// progress (0..1) over a constant wall-clock duration, with a static hold in the
/// middle for slides/overlays long enough to have one.
/// </summary>
public class AnimatedTextEngine : IDisposable
{
    private readonly CanvasDevice _device;
    private bool _disposed;

    // Entrance and exit run for a CONSTANT wall-clock duration (in seconds), so the
    // motion always feels the same regardless of how long the slide is held or how
    // much text it shows. The middle is a static hold that absorbs any extra time.
    // For very short slides the phases shrink proportionally so they always fit.
    private const double EntranceSeconds = 0.6;
    private const double ExitSeconds = 0.6;

    // Continuous-motion rates, expressed per second so they don't stretch with duration.
    private const double TypewriterCharsPerSecond = 28.0;
    private const double TypewriterEraseCharsPerSecond = 38.0;
    // Each typed character fades on over this many character-steps (~90ms at 28 chars/s)
    // instead of popping in, like a modern motion-graphics typewriter.
    private const double TypewriterFadeChars = 2.5;
    private const double WaveHz = 0.55;           // slow, breathing drift rather than a bob

    // Reusable scratch target for DrawBlurredText (the ZoomBlurIn whole-text path).
    // A DrawAnimatedText call sequence for one overlay/slide frame can invoke this
    // several times in a row (e.g. TextOverlayRenderer's OutlineShadow background draws
    // a shadow pass, up to 8 outline passes, and a fill pass — all through this engine),
    // and each call used to allocate a brand-new full-frame CanvasRenderTarget. Caching
    // one target here (allocate-then-swap, keyed on device+size) turns that into a single
    // allocation that is reused both within a frame and across frames, which is the fix
    // for the render-target churn described in the "OutlineShadow x blurred animations"
    // review finding. Every call fully overwrites the target (Clear then Draw) before
    // reading it back, so reuse across passes/frames is safe.
    private CanvasRenderTarget? _blurScratch;
    private (int W, int H) _blurScratchKey;
    private readonly Dictionary<(PerCharacterKey Key, bool Lines), RevealLayout> _revealLayouts = [];

    public AnimatedTextEngine(CanvasDevice? device = null)
    {
        _device = device ?? CanvasDevice.GetSharedDevice();
    }

    /// <summary>
    /// Maps normalized <paramref name="progress"/> (0..1 over the whole slide) to
    /// independent entrance/exit progresses (each 0..1) that advance over a constant
    /// number of seconds. The hold in the middle grows or shrinks with the slide's
    /// duration while the entrance and exit motion stay at a fixed, consistent speed.
    /// </summary>
    public static (double InP, double OutP) ComputeInOutProgress(double progress, double durationSeconds)
        => ComputeInOutProgress(progress, durationSeconds, TextAnimationWindow.Auto(durationSeconds));

    /// <summary>
    /// Maps normalized <paramref name="progress"/> (0..1 over the whole slide) into
    /// entrance/exit progresses inside an explicit text-animation window.
    /// </summary>
    public static (double InP, double OutP) ComputeInOutProgress(
        double progress, double durationSeconds, TextAnimationWindow window)
    {
        double dur = Math.Max(0.001, durationSeconds);
        double elapsed = Math.Clamp(progress, 0, 1) * dur;

        double inStart = Math.Clamp(window.InStartSeconds, 0, dur);
        double outEnd = Math.Clamp(window.OutEndSeconds, inStart, dur);
        double windowLength = outEnd - inStart;
        double inSec = Math.Clamp(window.InDurationSeconds, 0, windowLength);
        double outSec = Math.Clamp(window.OutDurationSeconds, 0, windowLength);
        double total = inSec + outSec;
        if (total > windowLength && total > 1e-6)
        {
            double scale = windowLength / total;
            inSec *= scale;
            outSec = windowLength - inSec;
        }

        double inP = inSec > 1e-6
            ? Math.Clamp((elapsed - inStart) / inSec, 0, 1)
            : elapsed >= inStart ? 1 : 0;

        double outStart = outEnd - outSec;
        double outP = outSec > 1e-6
            ? Math.Clamp((elapsed - outStart) / outSec, 0, 1)
            : elapsed >= outEnd ? 1 : 0;
        return (inP, outP);
    }

    /// <summary>
    /// The whole-text animation envelope — scale, translation and opacity — at a given
    /// progress, for callers that need to animate something *alongside* the text (such as a
    /// text overlay's background box, which must move and fade with its text rather than
    /// sitting statically behind it). Per-character animations have no single whole-text
    /// transform, so they report an identity transform with a plain fade envelope, which
    /// keeps a background box steady while its characters animate individually.
    /// </summary>
    public static (float Scale, float Tx, float Ty, double Opacity) ComputeEnvelope(
        TextSlideAnimation anim, double progress, double durationSeconds, int width, int height,
        TextAnimationWindow? window = null)
    {
        var effectiveWindow = window ?? TextAnimationWindow.Auto(durationSeconds);
        var (inP, outP) = ComputeInOutProgress(progress, durationSeconds, effectiveWindow);

        // Typewriter (with or without caret) draws the text fully opaque for its whole
        // duration (see DrawAnimatedText) — the background must not fade with it.
        if (anim is TextSlideAnimation.TypeWriter or TextSlideAnimation.TypewriterCaret)
            return (1f, 0f, 0f, 1.0);

        if (IsPerCharacter(anim))
            return (1f, 0f, 0f, Math.Clamp(FadeOn(inP) * FadeOff(outP), 0, 1));

        if (anim is TextSlideAnimation.WordReveal or TextSlideAnimation.LineReveal)
            return (1f, 0f, 0f, MotionEaseOut(inP) * (1 - MotionEaseIn(outP)));

        var (scale, tx, ty, _, opacity) = ComputeWholeState(anim, inP, outP, width, height);
        return (scale, tx, ty, opacity);
    }

    // ─────────────────────────── Core dispatch ───────────────────────────

    public void DrawAnimatedText(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect,
        Color baseColor, TextSlideAnimation anim, double progress,
        int canvasWidth, int canvasHeight, float fontSize, double durationSeconds,
        TextAnimationWindow? window = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrEmpty(text)) return;

        var effectiveWindow = window ?? TextAnimationWindow.Auto(durationSeconds);
        double elapsedSeconds = WindowElapsedSeconds(progress, durationSeconds, effectiveWindow);
        double windowDurationSeconds = WindowDurationSeconds(durationSeconds, effectiveWindow);
        var (inP, outP) = ComputeInOutProgress(progress, durationSeconds, effectiveWindow);

        if (anim is TextSlideAnimation.WordReveal or TextSlideAnimation.LineReveal)
        {
            if (WindowGate(progress, durationSeconds, effectiveWindow) > 0)
                DrawReveal(ds, text, format, rect, baseColor, anim, inP, outP, fontSize);
            return;
        }

        if (IsPerCharacter(anim))
        {
            DrawPerCharacter(ds, text, format, rect, baseColor, anim, inP, outP, elapsedSeconds, fontSize);
            return;
        }

        float cx = (float)(rect.X + rect.Width / 2);
        float cy = (float)(rect.Y + rect.Height / 2);

        // Typewriter (with optional caret): type in place, then erase — at a constant rate.
        if (anim is TextSlideAnimation.TypeWriter or TextSlideAnimation.TypewriterCaret)
        {
            if (elapsedSeconds < 0 || elapsedSeconds >= windowDurationSeconds)
                return;

            DrawTypewriter(ds, text, format, rect, baseColor, elapsedSeconds, windowDurationSeconds,
                fontSize, anim == TextSlideAnimation.TypewriterCaret);
            return;
        }

        if (anim == TextSlideAnimation.Reveal)
        {
            if (WindowTrimsText(durationSeconds, effectiveWindow)
                && WindowGate(progress, durationSeconds, effectiveWindow) <= 0)
                return;
            DrawSoftWipe(ds, text, format, rect, baseColor, inP, outP, fontSize);
            return;
        }

        var (scale, tx, ty, blur, opacity) = ComputeWholeState(anim, inP, outP, canvasWidth, canvasHeight);
        if (WindowTrimsText(durationSeconds, effectiveWindow))
            opacity *= WindowGate(progress, durationSeconds, effectiveWindow);
        if (opacity <= 0.002) return;
        var col = WithAlpha(baseColor, opacity);

        if (blur > 0.25f)
        {
            DrawBlurredText(ds, text, format, rect, col, blur, MotionBlurAngle(anim),
                scale, tx, ty, cx, cy, canvasWidth, canvasHeight);
            return;
        }

        var saved = ds.Transform;
        ds.Transform =
            Matrix3x2.CreateScale(scale, new Vector2(cx, cy)) *
            Matrix3x2.CreateTranslation(tx, ty) * saved;
        ds.DrawText(text, rect, col, format);
        ds.Transform = saved;
    }

    // ─────────────────────── Per-character engine ────────────────────────

    private sealed record RevealLayout(CanvasTextLayout Layout, Rect[] Masks) : IDisposable
    {
        public void Dispose() => Layout.Dispose();
    }

    private RevealLayout GetRevealLayout(string text, CanvasTextFormat format, Rect rect, bool lines)
    {
        var key = (new PerCharacterKey(
            text, format.FontFamily, format.FontSize, format.FontWeight.Weight, format.FontStyle,
            format.HorizontalAlignment, format.VerticalAlignment, format.WordWrapping,
            (float)rect.Width, (float)rect.Height), lines);
        if (_revealLayouts.TryGetValue(key, out var cached))
            return cached;

        var layout = new CanvasTextLayout(_device, text, format, (float)rect.Width, (float)rect.Height);
        try
        {
            var masks = new List<Rect>();
            if (lines)
            {
                int start = 0;
                foreach (var line in layout.LineMetrics)
                {
                    AddMasks(start, line.CharacterCount);
                    start += line.CharacterCount;
                }
            }
            else
            {
                int start = 0;
                while (start < text.Length)
                {
                    while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
                    int end = start;
                    while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                    AddMasks(start, end - start);
                    start = end;
                }
            }

            var clips = masks.ToArray();
            for (int i = 0; i < clips.Length; i++)
            {
                var bounds = masks[i];
                double left = Math.Min(0, bounds.X - format.FontSize * 0.25);
                double right = Math.Max(rect.Width, bounds.Right + format.FontSize * 0.25);
                for (int j = 0; j < masks.Count; j++)
                {
                    if (i == j || Math.Abs(masks[j].Y - bounds.Y) > 0.5) continue;
                    var neighbor = masks[j];
                    if (neighbor.Right <= bounds.X)
                        left = Math.Max(left, (neighbor.Right + bounds.X) / 2);
                    if (neighbor.X >= bounds.Right)
                        right = Math.Min(right, (bounds.Right + neighbor.X) / 2);
                }
                // Put mask edges in the whitespace gutters, not on glyph advances:
                // italic overhangs must not pop into view when the hold begins.
                clips[i] = new Rect(left, bounds.Y, right - left, bounds.Height);
            }

            var built = new RevealLayout(layout, clips);
            if (_revealLayouts.Count >= MaxPerCharacterLayouts)
            {
                foreach (var entry in _revealLayouts.Values) entry.Dispose();
                _revealLayouts.Clear();
            }
            _revealLayouts[key] = built;
            return built;

            void AddMasks(int start, int count)
            {
                if (count <= 0) return;
                var run = new List<Rect>();
                foreach (var region in layout.GetCharacterRegions(start, count))
                {
                    var bounds = region.LayoutBounds;
                    if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                    int sameLine = run.FindIndex(r => Math.Abs(r.Y - bounds.Y) <= 0.5);
                    if (sameLine < 0)
                    {
                        run.Add(bounds);
                        continue;
                    }
                    var previous = run[sameLine];
                    double left = Math.Min(previous.X, bounds.X);
                    double top = Math.Min(previous.Y, bounds.Y);
                    run[sameLine] = new Rect(left, top,
                        Math.Max(previous.Right, bounds.Right) - left,
                        Math.Max(previous.Bottom, bounds.Bottom) - top);
                }
                masks.AddRange(run);
            }
        }
        catch
        {
            layout.Dispose();
            throw;
        }
    }

    private void DrawReveal(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect, Color color,
        TextSlideAnimation animation, double inP, double outP, float fontSize)
    {
        var reveal = GetRevealLayout(text, format, rect, animation == TextSlideAnimation.LineReveal);
        var origin = new Vector2((float)rect.X, (float)rect.Y);
        if (inP >= 1 && outP <= 0)
        {
            ds.DrawTextLayout(reveal.Layout, origin, color);
            return;
        }

        var saved = ds.Transform;
        try
        {
            for (int i = 0; i < reveal.Masks.Length; i++)
            {
                var (offset, opacity) = ComputeRevealState(inP, outP, i, reveal.Masks.Length);
                if (opacity <= 0) continue;
                var bounds = reveal.Masks[i];
                var mask = new Rect(rect.X + bounds.X, rect.Y + bounds.Y, bounds.Width, bounds.Height);
                // Clip the original shaped layout, not separately drawn letters: kerning,
                // ligatures, combining marks and bidirectional shaping stay intact.
                using var layer = ds.CreateLayer((float)opacity, mask);
                ds.Transform = Matrix3x2.CreateTranslation(0, offset * fontSize) * saved;
                using (ds.CreateLayer(1f, mask))
                    ds.DrawTextLayout(reveal.Layout, origin, color);
                ds.Transform = saved;
            }
        }
        finally
        {
            ds.Transform = saved;
        }
    }

    internal static (float OffsetEm, double Opacity) ComputeRevealState(
        double inP, double outP, int index, int count)
    {
        double fraction = count <= 1 ? 0 : (double)index / (count - 1);
        double enter = Math.Clamp((inP - fraction * 0.38) / 0.62, 0, 1);
        double exit = Math.Clamp((outP - fraction * 0.16) / 0.84, 0, 1);
        double settled = MotionEaseOut(enter);
        double departed = MotionEaseIn(exit);
        return ((float)((1 - settled) * 0.72 - departed * 0.28),
            MotionEaseOut(Math.Clamp(enter / 0.75, 0, 1)) * (1 - departed));
    }

    private static double MotionEaseOut(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 5);
    private static double MotionEaseIn(double t) => Math.Pow(Math.Clamp(t, 0, 1), 3);

    /// <summary>
    /// Exponential ease-out normalised to hit exactly 1 — the long, decelerating settle that
    /// makes motion read as designed rather than as a linear tween.
    /// </summary>
    internal static double ExpoOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t >= 1) return 1;
        const double floor = 1.0 / 1024.0;
        return (1 - Math.Pow(2, -10 * t)) / (1 - floor);
    }

    /// <summary>
    /// Under-damped spring step (damping ratio 0.72): a single ~4% overshoot that settles
    /// inside the window — the soft landing of an Apple Motion spring, not a cartoon bounce.
    /// </summary>
    internal static double Spring(double t)
    {
        t = Math.Clamp(t, 0, 1);
        if (t >= 1) return 1;
        const double zeta = 0.72, omega = 9.0;
        double root = Math.Sqrt(1 - zeta * zeta);
        double wd = omega * root;
        return 1 - Math.Exp(-zeta * omega * t) * (Math.Cos(wd * t) + zeta / root * Math.Sin(wd * t));
    }

    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Opacity leads the motion: fully on by 55% of the entrance window.</summary>
    private static double FadeOn(double inP) => MotionEaseOut(Math.Clamp(inP / 0.55, 0, 1));

    private static double FadeOff(double outP) => 1 - SmoothStep(outP);

    /// <summary>
    /// Legacy <see cref="TextSlideAnimation.Reveal"/>: a feathered gradient wipe across the
    /// shaped text bounds (not the whole text box) while the glyphs drift with the wipe, then
    /// a matching feathered wipe-off in the same direction on exit.
    /// </summary>
    private void DrawSoftWipe(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect, Color color,
        double inP, double outP, float fontSize)
    {
        var layout = GetRevealLayout(text, format, rect, lines: true).Layout;
        var origin = new Vector2((float)rect.X, (float)rect.Y);
        if (inP >= 1 && outP <= 0)
        {
            ds.DrawTextLayout(layout, origin, color);
            return;
        }

        var bounds = layout.LayoutBounds;
        double left = rect.X + bounds.X;
        double span = Math.Max(1, bounds.Width);
        double feather = Math.Max(fontSize * 1.4, span * 0.18);
        float top = (float)(rect.Y + bounds.Y);
        float bottom = (float)(rect.Y + bounds.Bottom);

        double inEdge = left - feather + (span + feather) * MotionEaseOut(inP);
        double outEdge = left - feather + (span + feather) * MotionEaseIn(outP);
        if (inEdge <= left - feather + 0.5 || outEdge >= left + span - 0.5) return;

        var opaque = Color.FromArgb(255, 255, 255, 255);
        var clear = Color.FromArgb(0, 255, 255, 255);
        using var inBrush = new CanvasLinearGradientBrush(ds, opaque, clear)
        {
            StartPoint = new Vector2((float)inEdge, top),
            EndPoint = new Vector2((float)(inEdge + feather), top),
        };
        using var outBrush = new CanvasLinearGradientBrush(ds, clear, opaque)
        {
            StartPoint = new Vector2((float)outEdge, bottom),
            EndPoint = new Vector2((float)(outEdge + feather), bottom),
        };

        float drift = (float)((1 - ExpoOut(inP)) * -fontSize * 0.35 + MotionEaseIn(outP) * fontSize * 0.25);
        var saved = ds.Transform;
        try
        {
            using (ds.CreateLayer(inBrush))
            using (ds.CreateLayer(outBrush))
            {
                ds.Transform = Matrix3x2.CreateTranslation(drift, 0) * saved;
                ds.DrawTextLayout(layout, origin, color);
            }
        }
        finally
        {
            ds.Transform = saved;
        }
    }

    private void DrawPerCharacter(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect,
        Color baseColor, TextSlideAnimation anim, double inP, double outP,
        double elapsedSeconds, float fontSize)
    {
        var shaped = GetGlyphLayout(text, format, rect);
        var origin = new Vector2((float)rect.X, (float)rect.Y);
        if (anim != TextSlideAnimation.Wave && inP >= 1 && outP <= 0)
        {
            ds.DrawTextLayout(shaped.Layout, origin, baseColor);
            return;
        }

        var slots = shaped.Slots;
        var saved = ds.Transform;
        try
        {
            for (int i = 0; i < slots.Length; i++)
            {
                var slot = slots[i];
                var b = slot.Bounds;
                double frac = slots.Length <= 1 ? 0 : (double)i / (slots.Length - 1);
                float relX = (float)(b.X + b.Width / 2 - slot.LineCenterX);
                var p = ComputeCharParams(anim, inP, outP, elapsedSeconds, frac, i, fontSize, relX);
                if (p.Opacity <= 0.003) continue;

                // Pivot near the baseline so scale/tilt feel anchored, not spun about the middle.
                var pivot = new Vector2((float)(rect.X + b.X + b.Width / 2), (float)(rect.Y + b.Y + b.Height * 0.8));
                ds.Transform =
                    Matrix3x2.CreateRotation(p.Angle, pivot) *
                    Matrix3x2.CreateScale(p.Scale, pivot) *
                    Matrix3x2.CreateTranslation(p.Dx, p.Dy) * saved;

                // Each glyph is a clipped slice of the one shaped layout: kerning, ligatures,
                // combining marks and complex scripts stay exactly as they rest.
                var m = slot.Mask;
                using (ds.CreateLayer((float)p.Opacity, new Rect(rect.X + m.X, rect.Y + m.Y, m.Width, m.Height)))
                    ds.DrawTextLayout(shaped.Layout, origin, baseColor);
            }
        }
        finally
        {
            ds.Transform = saved;
        }
    }

    // ── Shaped glyph layout cache ──
    //
    // One CanvasTextLayout per text/format/box, plus a partition of the plane into one mask
    // per visible text element (masks meet at the midpoints between neighbours, so at rest
    // the slices tile seamlessly and overhangs are drawn by exactly one slice).

    private const int MaxPerCharacterLayouts = 8;

    private readonly record struct PerCharacterKey(
        string Text, string Family, float Size, ushort Weight, FontStyle Style,
        CanvasHorizontalAlignment HAlign, CanvasVerticalAlignment VAlign,
        CanvasWordWrapping Wrapping, float Width, float Height);

    private readonly record struct GlyphSlot(Rect Bounds, Rect Mask, double LineCenterX);

    private sealed record GlyphLayout(CanvasTextLayout Layout, GlyphSlot[] Slots) : IDisposable
    {
        public void Dispose() => Layout.Dispose();
    }

    private readonly Dictionary<PerCharacterKey, GlyphLayout> _perCharacterLayouts = [];

    private GlyphLayout GetGlyphLayout(string text, CanvasTextFormat format, Rect rect)
    {
        var key = new PerCharacterKey(
            text, format.FontFamily, format.FontSize, format.FontWeight.Weight, format.FontStyle,
            format.HorizontalAlignment, format.VerticalAlignment, format.WordWrapping,
            (float)rect.Width, (float)rect.Height);

        if (_perCharacterLayouts.TryGetValue(key, out var cached))
            return cached;

        var built = BuildGlyphLayout(text, format, rect);
        if (_perCharacterLayouts.Count >= MaxPerCharacterLayouts)
            ClearPerCharacterLayouts();
        _perCharacterLayouts[key] = built;
        return built;
    }

    private GlyphLayout BuildGlyphLayout(string text, CanvasTextFormat format, Rect rect)
    {
        var layout = new CanvasTextLayout(_device, text, format, (float)rect.Width, (float)rect.Height);
        try
        {
            var elements = new List<Rect>();
            var e = System.Globalization.StringInfo.GetTextElementEnumerator(text);
            while (e.MoveNext())
            {
                string element = e.GetTextElement();
                if (string.IsNullOrWhiteSpace(element)) continue;

                CanvasTextLayoutRegion[] regions;
                try { regions = layout.GetCharacterRegions(e.ElementIndex, element.Length); }
                catch { continue; }

                Rect? union = null;
                foreach (var region in regions)
                {
                    var rb = region.LayoutBounds;
                    if (rb.Width <= 0 || rb.Height <= 0) continue;
                    if (union is not { } u) { union = rb; continue; }
                    double l = Math.Min(u.X, rb.X), t = Math.Min(u.Y, rb.Y);
                    union = new Rect(l, t, Math.Max(u.Right, rb.Right) - l, Math.Max(u.Bottom, rb.Bottom) - t);
                }
                if (union is { } bounds) elements.Add(bounds);
            }

            double em = format.FontSize;
            var lines = elements.Select(b => b.Y).Distinct().OrderBy(y => y).ToList();
            var lineGroups = lines
                .Select(y => elements.Select((b, i) => (b, i)).Where(x => Math.Abs(x.b.Y - y) <= 0.5).ToList())
                .Where(g => g.Count > 0)
                .ToList();

            // Merge near-duplicate Y keys (sub-pixel differences) into the first matching line.
            var slots = new GlyphSlot[elements.Count];
            var assigned = new bool[elements.Count];
            var bands = new List<(double Top, double Bottom, List<(Rect b, int i)> Items)>();
            foreach (var group in lineGroups)
            {
                var items = group.Where(x => !assigned[x.i]).ToList();
                if (items.Count == 0) continue;
                foreach (var x in items) assigned[x.i] = true;
                bands.Add((items.Min(x => x.b.Y), items.Max(x => x.b.Bottom), items));
            }

            for (int li = 0; li < bands.Count; li++)
            {
                var (lineTop, lineBottom, items) = bands[li];
                double top = li == 0 ? lineTop - em * 2 : (bands[li - 1].Bottom + lineTop) / 2;
                double bottom = li == bands.Count - 1 ? lineBottom + em * 2 : (lineBottom + bands[li + 1].Top) / 2;
                double lineLeft = items.Min(x => x.b.X), lineRight = items.Max(x => x.b.Right);
                double lineCenter = (lineLeft + lineRight) / 2;

                var ordered = items.OrderBy(x => x.b.X).ToList();
                for (int k = 0; k < ordered.Count; k++)
                {
                    var (b, index) = ordered[k];
                    double left = k == 0 ? b.X - em * 2 : (ordered[k - 1].b.Right + b.X) / 2;
                    double right = k == ordered.Count - 1 ? b.Right + em * 2 : (b.Right + ordered[k + 1].b.X) / 2;
                    if (right < left) (left, right) = (right, left);
                    slots[index] = new GlyphSlot(b, new Rect(left, top, right - left, bottom - top), lineCenter);
                }
            }

            return new GlyphLayout(layout, slots);
        }
        catch
        {
            layout.Dispose();
            throw;
        }
    }

    private void ClearPerCharacterLayouts()
    {
        foreach (var entry in _perCharacterLayouts.Values)
            entry.Dispose();
        _perCharacterLayouts.Clear();
    }

    internal readonly record struct CharParams(float Dx, float Dy, float Scale, float Angle, double Opacity);

    /// <summary>
    /// Per-glyph motion for the kinetic-typography presets. Every preset uses overlapping
    /// staggers, exponential/spring settles and small em-relative travel, with opacity leading
    /// the movement on the way in and a quicker, tighter stagger on the way out.
    /// </summary>
    internal static CharParams ComputeCharParams(
        TextSlideAnimation anim, double inP, double outP, double elapsedSeconds,
        double frac, int index, float fontSize, float relX = 0)
    {
        double em = fontSize;

        if (anim == TextSlideAnimation.TrackingIn)
        {
            // AE-style tracking: the whole word converges from wide spacing together.
            double arriveT = 1 - ExpoOut(inP);
            double leaveT = MotionEaseIn(outP);
            float dxT = (float)(relX * (arriveT * 0.55 + leaveT * 0.22));
            return new CharParams(dxT, 0, 1f, 0f, FadeOn(inP / 0.9) * FadeOff(outP));
        }

        double inSpread = anim == TextSlideAnimation.RotateIn ? 0.4 : 0.5;
        const double outSpread = 0.3;
        double inCp = Math.Clamp((inP - frac * inSpread) / (1 - inSpread), 0, 1);
        double outCp = Math.Clamp((outP - frac * outSpread) / (1 - outSpread), 0, 1);
        double arrive = 1 - ExpoOut(inCp);
        double leave = MotionEaseIn(outCp);
        double opacity = FadeOn(inCp) * FadeOff(outCp);

        switch (anim)
        {
            case TextSlideAnimation.Wave:
            {
                // Rises in like a cascade, then drifts on a slow travelling sine.
                double drift = Math.Sin(elapsedSeconds * (2 * Math.PI * WaveHz) - index * 0.42) * em * 0.08;
                return new CharParams(0, (float)(drift + arrive * em * 0.35 - leave * em * 0.2), 1f, 0f, opacity);
            }
            case TextSlideAnimation.CascadeFadeUp:
                return new CharParams(0, (float)(arrive * em * 0.42 - leave * em * 0.28), 1f, 0f, opacity);
            case TextSlideAnimation.CascadePop:
            {
                float s = (float)((0.55 + 0.45 * Spring(inCp)) * (1 - leave * 0.25));
                return new CharParams(0, (float)(arrive * em * 0.12), Math.Max(0, s), 0f, opacity);
            }
            case TextSlideAnimation.RotateIn:
            {
                // Subtle tilt-up from the baseline (~15°), not a full spin.
                float angle = (float)(-arrive * 0.26 + leave * 0.12);
                return new CharParams(0, (float)(arrive * em * 0.3 - leave * em * 0.15), 1f, angle, opacity);
            }
            case TextSlideAnimation.BounceIn:
            {
                // Soft drop that lands on a damped spring — one gentle settle, no bouncing.
                double fall = 1 - Spring(inCp);
                return new CharParams(0, (float)(-fall * em * 0.6 - leave * em * 0.3), 1f, 0f, opacity);
            }
            default:
                return new CharParams(0, 0, 1f, 0f, opacity);
        }
    }
    // ───────────────────────── Whole-text helpers ────────────────────────

    /// <summary>
    /// Computes the combined entrance + exit state for a whole-text animation.
    /// Returns scale, translation, blur amount, and opacity for the given progress.
    /// </summary>
    /// <remarks>
    /// Motion-design rules shared by every preset: opacity leads the movement (fully on by
    /// ~55% of the entrance), arrivals settle on a long exponential tail (or a lightly damped
    /// spring for scale), exits accelerate away with a cubic ease-in, travel is small and
    /// resolution-relative, and blur reads as motion blur — directional along the travel
    /// axis for slides — rather than as a fog layer.
    /// </remarks>
    public static (float Scale, float Tx, float Ty, float Blur, double Opacity) ComputeWholeState(
        TextSlideAnimation anim, double inP, double outP, int width, int height)
    {
        double arrive = 1 - ExpoOut(inP);
        double leave = MotionEaseIn(outP);
        double k = Math.Max(1, height) / 1080.0;

        float scale = 1f, tx = 0f, ty = 0f, blur = 0f;
        double opacity = FadeOn(inP) * FadeOff(outP);

        switch (anim)
        {
            case TextSlideAnimation.None:
                opacity = 1;
                break;

            case TextSlideAnimation.FadeIn:
                // A breath of scale and focus so even the plainest fade has depth.
                scale = (float)(1 - arrive * 0.012 + leave * 0.008);
                blur = (float)((arrive * 3 + leave * 3) * k);
                break;

            case TextSlideAnimation.SlideUp:
            case TextSlideAnimation.SlideDown:
            {
                double travel = height * 0.045;
                double dir = anim == TextSlideAnimation.SlideUp ? 1 : -1;
                ty = (float)(dir * (arrive * travel - leave * travel * 0.6));
                blur = (float)((arrive * 10 + leave * 8) * k);
                break;
            }
            case TextSlideAnimation.SlideLeft:
            case TextSlideAnimation.SlideRight:
            {
                double travel = height * 0.06;
                double dir = anim == TextSlideAnimation.SlideLeft ? 1 : -1;
                tx = (float)(dir * (arrive * travel - leave * travel * 0.6));
                blur = (float)((arrive * 10 + leave * 8) * k);
                break;
            }

            case TextSlideAnimation.ScalePop:
                // Grows from 88% on a soft spring (one ~4% settle), recedes slightly on exit.
                scale = (float)(0.88 + 0.12 * Spring(inP) - leave * 0.05);
                blur = (float)((arrive * 8 + leave * 5) * k);
                break;

            case TextSlideAnimation.ZoomBlurIn:
                // Rushes in from just in front of the lens, out of focus, and racks into place.
                scale = (float)(1 + arrive * 0.22 + leave * 0.1);
                blur = (float)((arrive * 26 + leave * 16) * k);
                break;

            case TextSlideAnimation.SoftFocus:
            {
                double softArrive = 1 - MotionEaseOut(inP);
                scale = (float)(1 - softArrive * 0.025 + leave * 0.015);
                blur = (float)((softArrive * 9 + leave * 6) * k);
                opacity = MotionEaseOut(inP) * (1 - leave);
                break;
            }

            default:
                break;
        }

        return (scale, tx, ty, blur, Math.Clamp(opacity, 0, 1));
    }

    /// <summary>Directional motion-blur angle (radians) for slides; null for a radial/defocus blur.</summary>
    internal static float? MotionBlurAngle(TextSlideAnimation anim) => anim switch
    {
        TextSlideAnimation.SlideUp or TextSlideAnimation.SlideDown => (float)(Math.PI / 2),
        TextSlideAnimation.SlideLeft or TextSlideAnimation.SlideRight => 0f,
        _ => null,
    };

    /// <summary>
    /// Types the text in place (the full layout is shaped once, so centred text never
    /// shifts as it grows) with each new character fading up over a short trail rather than
    /// popping on, then erases from the end at a constant rate.
    /// </summary>
    private void DrawTypewriter(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect, Color color,
        double elapsedSeconds, double durationSeconds, float fontSize, bool caret)
    {
        int[] starts = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        int n = starts.Length;
        double total = n + TypewriterFadeChars;
        double dur = Math.Max(0.001, durationSeconds);
        double eraseSeconds = Math.Min(total / TypewriterEraseCharsPerSecond, dur * 0.3);
        double eraseStart = dur - eraseSeconds;
        double typed = Math.Min(elapsedSeconds * TypewriterCharsPerSecond, total);
        double erase = eraseSeconds > 1e-6 ? Math.Clamp((elapsedSeconds - eraseStart) / eraseSeconds, 0, 1) : 0;
        double shown = Math.Max(0, typed - erase * total);
        bool typing = erase > 0 || elapsedSeconds * TypewriterCharsPerSecond < total;

        var origin = new Vector2((float)rect.X, (float)rect.Y);
        using var layout = new CanvasTextLayout(_device, text, format, (float)rect.Width, (float)rect.Height);
        for (int i = 0; i < n; i++)
        {
            int len = (i + 1 < n ? starts[i + 1] : text.Length) - starts[i];
            double a = Math.Clamp((shown - i) / TypewriterFadeChars, 0, 1);
            layout.SetColor(starts[i], len, WithAlpha(color, a));
        }
        ds.DrawTextLayout(layout, origin, color);

        if (!caret) return;

        int visible = Math.Clamp((int)Math.Ceiling(shown), 0, n);
        var pos = visible == 0
            ? layout.GetCaretPosition(0, false, out var region)
            : layout.GetCaretPosition(starts[visible - 1], true, out region);
        double lineHeight = region.LayoutBounds.Height > 0 ? region.LayoutBounds.Height : fontSize * 1.2;

        double blink = typing
            ? 1
            : SmoothStep(Math.Cos(2 * Math.PI * elapsedSeconds / 1.06) * 1.5 + 0.5);
        if (blink <= 0.01) return;

        float caretW = Math.Max(2f, fontSize * 0.06f);
        var caretRect = new Rect(
            rect.X + pos.X + fontSize * 0.04,
            rect.Y + pos.Y + lineHeight * 0.12,
            caretW, lineHeight * 0.76);
        ds.FillRoundedRectangle(caretRect, caretW / 2, caretW / 2, WithAlpha(color, blink));
    }
    private static double WindowElapsedSeconds(
        double progress, double durationSeconds, TextAnimationWindow window)
    {
        double dur = Math.Max(0.001, durationSeconds);
        double elapsed = Math.Clamp(progress, 0, 1) * dur;
        double inStart = Math.Clamp(window.InStartSeconds, 0, dur);
        return elapsed - inStart;
    }

    private static double WindowDurationSeconds(double durationSeconds, TextAnimationWindow window)
    {
        double dur = Math.Max(0.001, durationSeconds);
        double inStart = Math.Clamp(window.InStartSeconds, 0, dur);
        double outEnd = Math.Clamp(window.OutEndSeconds, inStart, dur);
        return Math.Max(0.001, outEnd - inStart);
    }

    private static bool WindowTrimsText(double durationSeconds, TextAnimationWindow window)
    {
        double dur = Math.Max(0.001, durationSeconds);
        double inStart = Math.Clamp(window.InStartSeconds, 0, dur);
        double outEnd = Math.Clamp(window.OutEndSeconds, inStart, dur);
        return inStart > 1e-6 || outEnd < dur - 1e-6;
    }

    private static double WindowGate(double progress, double durationSeconds, TextAnimationWindow window)
    {
        double elapsed = Math.Clamp(progress, 0, 1) * Math.Max(0.001, durationSeconds);
        double inStart = Math.Clamp(window.InStartSeconds, 0, Math.Max(0.001, durationSeconds));
        double outEnd = Math.Clamp(window.OutEndSeconds, inStart, Math.Max(0.001, durationSeconds));
        return elapsed >= inStart && elapsed < outEnd ? 1 : 0;
    }

    private void DrawBlurredText(
        CanvasDrawingSession ds, string text, CanvasTextFormat format, Rect rect,
        Color color, float blurAmount, float? motionAngle, float scale, float tx, float ty,
        float cx, float cy, int width, int height)
    {
        // Reuse the cached scratch target instead of allocating a fresh full-frame
        // CanvasRenderTarget on every call — see the field doc comment on
        // _blurScratch for why this matters (OutlineShadow can invoke this engine up
        // to 10 times per frame for a ZoomBlurIn-animated overlay/slide).
        var rt = EnsureBlurScratch(width, height);
        using (var rds = rt.CreateDrawingSession())
        {
            rds.Clear(Color.FromArgb(0, 0, 0, 0));
            rds.DrawText(text, rect, color, format);
        }

        // Slides smear along their travel axis (a shutter-angle motion blur); everything
        // else defocuses uniformly.
        using ICanvasImage blur = motionAngle is { } angle
            ? new DirectionalBlurEffect
            {
                Source = rt,
                BlurAmount = blurAmount,
                Angle = angle,
                BorderMode = EffectBorderMode.Soft,
            }
            : new GaussianBlurEffect
            {
                Source = rt,
                BlurAmount = blurAmount,
                BorderMode = EffectBorderMode.Soft,
            };

        var saved = ds.Transform;
        ds.Transform =
            Matrix3x2.CreateScale(scale, new Vector2(cx, cy)) *
            Matrix3x2.CreateTranslation(tx, ty) * saved;
        ds.DrawImage(blur);
        ds.Transform = saved;
    }

    /// <summary>
    /// Returns the cached blur-scratch target, (re)allocating it via allocate-then-swap
    /// only when the size or device has changed (or it doesn't exist yet) — the normal
    /// case for a stable preview/export resolution is zero allocations after the first
    /// call. A failed allocation never leaves <see cref="_blurScratch"/> pointing at a
    /// disposed target, matching the pattern already used by
    /// <c>TextOverlayRenderer.EnsureBlurScratch</c>.
    /// </summary>
    private CanvasRenderTarget EnsureBlurScratch(int width, int height)
    {
        if (_blurScratch is null || _blurScratch.Device != _device || _blurScratchKey != (width, height))
        {
            var next = Win2DUtils.CreateRenderTarget(_device, width, height, 96, "text-slide blur scratch");
            _blurScratch?.Dispose();
            _blurScratch = next;
            _blurScratchKey = (width, height);
        }
        return _blurScratch;
    }

    /// <summary>
    /// Disposes the cached blur-scratch target. <see cref="AnimatedTextEngine"/> is a
    /// shared helper used by both <see cref="TextOverlayRenderer"/> (which now disposes
    /// its instance) and <c>TextSlideRenderer</c> (which currently does not — see that
    /// type's own review follow-up). Disposal here is intentionally idempotent and the
    /// only disposable state is this one bounded, keyed cache entry, so even an owner
    /// that never calls <see cref="Dispose"/> only leaks a single render target sized to
    /// its last-used resolution rather than growing unboundedly.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _blurScratch?.Dispose();
        ClearPerCharacterLayouts();
        foreach (var entry in _revealLayouts.Values) entry.Dispose();
        _revealLayouts.Clear();
        GC.SuppressFinalize(this);
    }

    // ───────────────────────────── Utilities ─────────────────────────────

    public static bool IsPerCharacter(TextSlideAnimation a) => a is
        TextSlideAnimation.CascadeFadeUp or
        TextSlideAnimation.CascadePop or
        TextSlideAnimation.Wave or
        TextSlideAnimation.TrackingIn or
        TextSlideAnimation.RotateIn or
        TextSlideAnimation.BounceIn;

    internal static CanvasTextFormat CreateFormat(
        string family, double size, bool bold, bool italic,
        CanvasHorizontalAlignment h, CanvasVerticalAlignment v, bool wrap) => new()
    {
        FontFamily = family,
        FontSize = (float)size,
        FontWeight = bold ? new FontWeight { Weight = 700 } : new FontWeight { Weight = 400 },
        FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
        HorizontalAlignment = h,
        VerticalAlignment = v,
        WordWrapping = wrap ? CanvasWordWrapping.WholeWord : CanvasWordWrapping.NoWrap,
    };

    private static Color WithAlpha(Color c, double opacity) =>
        Color.FromArgb((byte)(c.A * Math.Clamp(opacity, 0, 1)), c.R, c.G, c.B);

    internal static Color ParseColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return Color.FromArgb(255, 255, 255, 255);

        hex = hex.Trim().TrimStart('#');

        // Expand 3-digit (RGB) and 4-digit (ARGB) shorthand to full form.
        if (hex.Length == 3)
            hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
        else if (hex.Length == 4)
            hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2], hex[3], hex[3]);

        const System.Globalization.NumberStyles Style = System.Globalization.NumberStyles.HexNumber;
        var ci = System.Globalization.CultureInfo.InvariantCulture;

        if (hex.Length == 6 &&
            byte.TryParse(hex.AsSpan(0, 2), Style, ci, out var r) &&
            byte.TryParse(hex.AsSpan(2, 2), Style, ci, out var g) &&
            byte.TryParse(hex.AsSpan(4, 2), Style, ci, out var b))
            return Color.FromArgb(255, r, g, b);

        if (hex.Length == 8 &&
            byte.TryParse(hex.AsSpan(0, 2), Style, ci, out var a) &&
            byte.TryParse(hex.AsSpan(2, 2), Style, ci, out var r2) &&
            byte.TryParse(hex.AsSpan(4, 2), Style, ci, out var g2) &&
            byte.TryParse(hex.AsSpan(6, 2), Style, ci, out var b2))
            return Color.FromArgb(a, r2, g2, b2);

        return Color.FromArgb(255, 255, 255, 255);
    }
}
