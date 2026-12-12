using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Mixtri.Core.Timeline;
using Windows.Foundation;
using Windows.UI;

namespace Mixtri.Core.Processing;

/// <summary>
/// Renders transition effects between two frames (outgoing → incoming)
/// using Win2D compositing operations.
/// </summary>
public class TransitionRenderer : IDisposable
{
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    private readonly CanvasDevice _device;
    private readonly DeviceLostGuard _deviceLostGuard;
    private bool _disposed;

    public TransitionRenderer(CanvasDevice? device = null)
    {
        _device = device ?? GpuContext.GetSharedDevice();
        // [FIX 2] TransitionRenderer previously wired no DeviceLost guard at all, unlike
        // FrameCompositor and VideoEncoder — a lost device would surface here as whatever
        // raw exception Win2D happened to throw from the next draw call instead of the
        // same recoverable, user-facing exception the rest of the pipeline uses.
        _deviceLostGuard = new DeviceLostGuard(
            _device,
            "The graphics device was lost while rendering a transition. Retry after closing other GPU-heavy applications.");
    }

    /// <summary>
    /// Blends an outgoing frame and incoming frame based on the transition type and progress.
    /// </summary>
    /// <param name="outgoing">The frame being transitioned away from (can be null for fade-from-black).</param>
    /// <param name="incoming">The frame being transitioned to.</param>
    /// <param name="type">The transition effect type.</param>
    /// <param name="progress">
    /// Normalized progress of the transition (0 = fully outgoing, 1 = fully incoming). This is
    /// expected to already be <see cref="TransitionResolver.EasedProgress"/> — i.e. the caller
    /// has already run the raw linear progress through the segment's configured
    /// <see cref="TransitionEasing"/> curve (<c>CubicBezierEasing</c>). Every helper below
    /// therefore treats <paramref name="progress"/> as final motion/blend progress and must NOT
    /// apply any further easing/smoothing curve to it — doing so would double-ease the value and
    /// distort the user's configured curve. (Effects may still apply a curve to their own
    /// *intensity* envelope — e.g. a blur radius that peaks mid-transition — since that shapes
    /// the effect's identity, not overall progress; see <see cref="PeakEnvelope"/>.)
    /// </param>
    /// <param name="width">Output width in pixels.</param>
    /// <param name="height">Output height in pixels.</param>
    public CanvasRenderTarget Render(
        CanvasBitmap? outgoing,
        CanvasBitmap incoming,
        TransitionType type,
        double progress,
        int width,
        int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _deviceLostGuard.ThrowIfLost();

        progress = Math.Clamp(progress, 0, 1);

        // `target` is only handed to the caller (who owns disposal from then on) once the whole
        // body below completes successfully. If drawing-session creation or any helper/effect
        // throws, `target` must be disposed here — otherwise a failed render leaks a native GPU
        // resource, and the preview path retries a failing render every tick.
        var target = Win2DUtils.CreateRenderTarget(_device, width, height, 96, "transition output");
        try
        {
            RenderInto(target, outgoing, incoming, type, progress, width, height);
        }
        catch
        {
            target.Dispose();
            throw;
        }

        return target;
    }

    private static void RenderInto(
        CanvasRenderTarget target,
        CanvasBitmap? outgoing,
        CanvasBitmap incoming,
        TransitionType type,
        double progress,
        int width,
        int height)
    {
        using var ds = target.CreateDrawingSession();

        switch (type)
        {
            case TransitionType.Fade:
                RenderFade(ds, outgoing, incoming, progress, width, height, Black);
                break;
            case TransitionType.CrossFade:
                RenderCrossFade(ds, outgoing, incoming, progress, width, height);
                break;
            case TransitionType.SlideLeft:
                RenderSlide(ds, outgoing, incoming, progress, width, height, -1, 0);
                break;
            case TransitionType.SlideRight:
                RenderSlide(ds, outgoing, incoming, progress, width, height, 1, 0);
                break;
            case TransitionType.SlideUp:
                RenderSlide(ds, outgoing, incoming, progress, width, height, 0, -1);
                break;
            case TransitionType.SlideDown:
                RenderSlide(ds, outgoing, incoming, progress, width, height, 0, 1);
                break;
            case TransitionType.Wipe:
                // Legacy left-to-right wipe: reveal originates at the left edge, growing right.
                RenderWipe(ds, outgoing, incoming, progress, width, height, 1, 0);
                break;
            case TransitionType.WipeRight:
                // Right-to-left wipe: reveal originates at the right edge, growing left.
                RenderWipe(ds, outgoing, incoming, progress, width, height, -1, 0);
                break;
            case TransitionType.WipeUp:
                // Bottom-to-top wipe: reveal originates at the bottom edge, growing upward.
                RenderWipe(ds, outgoing, incoming, progress, width, height, 0, -1);
                break;
            case TransitionType.WipeDown:
                // Top-to-bottom wipe: reveal originates at the top edge, growing downward.
                RenderWipe(ds, outgoing, incoming, progress, width, height, 0, 1);
                break;
            case TransitionType.DipToWhite:
                RenderFade(ds, outgoing, incoming, progress, width, height, White);
                break;
            case TransitionType.ZoomBlur:
                RenderZoomBlur(ds, outgoing, incoming, progress, width, height);
                break;
            case TransitionType.WhipPanLeft:
                RenderWhipPan(ds, outgoing, incoming, progress, width, height, -1);
                break;
            case TransitionType.WhipPanRight:
                RenderWhipPan(ds, outgoing, incoming, progress, width, height, 1);
                break;
            case TransitionType.PushLeft:
                RenderPush(ds, outgoing, incoming, progress, width, height, -1, 0);
                break;
            case TransitionType.PushRight:
                RenderPush(ds, outgoing, incoming, progress, width, height, 1, 0);
                break;
            case TransitionType.PushUp:
                RenderPush(ds, outgoing, incoming, progress, width, height, 0, -1);
                break;
            case TransitionType.PushDown:
                RenderPush(ds, outgoing, incoming, progress, width, height, 0, 1);
                break;
            case TransitionType.Glitch:
                RenderGlitch(ds, outgoing, incoming, progress, width, height);
                break;
            case TransitionType.FocusDissolve:
            case TransitionType.LiftDissolve:
                RenderMotionDissolve(ds, outgoing, incoming, type, progress, width, height);
                break;
            default:
                // None (and any future unhandled member) — no transition, hard cut to incoming.
                // Scaled into the output rect like every other helper: incoming may render at a
                // different resolution than the requested output (a text slide renders at
                // project resolution, a video frame at its own source resolution), and drawing
                // it at native size would crop a larger bitmap or leave the frame partially
                // uncovered (transparent) for a smaller one. `None` is user-selectable and is
                // also the default for any unconfigured boundary, so this is genuinely reachable
                // with mismatched sizes — not just a defensive fallback.
                ds.DrawImage(incoming, new Rect(0, 0, width, height),
                    new Rect(0, 0, incoming.SizeInPixels.Width, incoming.SizeInPixels.Height));
                break;
        }
    }

    /// <summary>
    /// Dip through a solid colour with depth: the outgoing frame drifts ~3% toward camera and
    /// softens as it fades, the incoming settles back from the same push as it resolves, and the
    /// two overlap briefly around the midpoint so the dip breathes instead of hard-switching.
    /// <see cref="TransitionType.Fade"/> dips through black; <see cref="TransitionType.DipToWhite"/>
    /// through white.
    /// </summary>
    private static void RenderFade(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, Color through)
    {
        ds.Clear(through);
        double t = progress;
        float soften = (float)(PeakEnvelope(t) * 6 * height / 1080.0);

        float outOpacity = (float)Math.Clamp(1 - t / 0.55, 0, 1);
        if (outOpacity > 0)
        {
            if (outgoing is not null)
            {
                DrawTransformed(ds, outgoing, width, height, (float)(1 + 0.03 * t), 0, 0,
                    soften, null, CanvasEdgeBehavior.Clamp, outOpacity);
            }
            else
            {
                // Fade-from-black contract (see Render's `outgoing` doc) holds for every dip
                // colour: with no outgoing frame, black stands in for it at the same opacity.
                ds.FillRectangle(new Rect(0, 0, width, height),
                    Color.FromArgb((byte)Math.Round(outOpacity * 255), 0, 0, 0));
            }
        }

        float inOpacity = (float)Math.Clamp((t - 0.45) / 0.55, 0, 1);
        if (inOpacity > 0)
        {
            DrawTransformed(ds, incoming, width, height, (float)(1 + 0.03 * (1 - t)), 0, 0,
                soften, null, CanvasEdgeBehavior.Clamp, inOpacity);
        }
    }
    /// <summary>Direct crossfade: outgoing and incoming blend simultaneously.</summary>
    private static void RenderCrossFade(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height)
    {
        var destRect = new Rect(0, 0, width, height);
        var inSrcRect = new Rect(0, 0,
            incoming.SizeInPixels.Width, incoming.SizeInPixels.Height);

        if (outgoing is null)
        {
            // Fade-from-black contract (see Render's `outgoing` doc): with nothing to dissolve
            // from, black IS the outgoing side, so clearing to it and fading the incoming in over
            // the top is the intended result rather than a dip.
            ds.Clear(Black);
            ds.DrawImage(incoming, destRect, inSrcRect, (float)progress);
            return;
        }

        // Draw the outgoing frame FULLY OPAQUE and dissolve the incoming over it, rather than
        // layering both at partial opacity. Source-over of two partial layers does not sum to an
        // even blend: over an opaque black clear, progress 0.5 composites to
        // 0.25*outgoing + 0.5*incoming + 0.25*black — the picture visibly dips dark through the
        // middle of every dissolve. Drawing outgoing opaque makes the single "over" blend below
        // resolve to exactly (1-progress)*outgoing + progress*incoming, and the destination is
        // already fully opaque so the result stays alpha 1 without needing a clear at all.
        // RenderGlitch composites its base layer through this method, so it inherits the fix.
        var outSrcRect = new Rect(0, 0,
            outgoing.SizeInPixels.Width, outgoing.SizeInPixels.Height);
        ds.DrawImage(outgoing, destRect, outSrcRect, 1f);
        ds.DrawImage(incoming, destRect, inSrcRect, (float)progress);
    }

    /// <summary>
    /// Restrained scene motion over an opaque dissolve. Edge extension prevents dark seams
    /// during the lift and focus pull; motion uses the resolver's already-eased progress.
    /// </summary>
    private static void RenderMotionDissolve(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        TransitionType type, double progress, int width, int height)
    {
        ds.Clear(Black);
        if (outgoing is not null)
            Draw(outgoing, incomingSide: false, 1f);
        Draw(incoming, incomingSide: true, (float)progress);

        void Draw(CanvasBitmap bitmap, bool incomingSide, float opacity)
        {
            var (scale, offsetY, blurPixels) = MotionDissolveState(type, progress, incomingSide, height);
            float w = bitmap.SizeInPixels.Width;
            float h = bitmap.SizeInPixels.Height;
            using var border = new BorderEffect
            {
                Source = bitmap,
                ExtendX = CanvasEdgeBehavior.Clamp,
                ExtendY = CanvasEdgeBehavior.Clamp,
            };
            using var transform = new Transform2DEffect
            {
                Source = border,
                TransformMatrix = Matrix3x2.CreateScale(scale, new Vector2(w / 2, h / 2)) *
                    Matrix3x2.CreateTranslation(0, offsetY * h / height),
            };
            using var blur = new GaussianBlurEffect
            {
                Source = transform,
                BlurAmount = CompensateBlurForScale(blurPixels, w, h, width, height),
                BorderMode = EffectBorderMode.Hard,
            };
            ds.DrawImage(blur, new Rect(0, 0, width, height), new Rect(0, 0, w, h), opacity);
        }
    }

    internal static (float Scale, float OffsetY, float Blur) MotionDissolveState(
        TransitionType type, double progress, bool incoming, int height)
    {
        double t = Math.Clamp(progress, 0, 1);
        double distance = incoming ? 1 - t : t;
        if (type == TransitionType.LiftDissolve)
            return (1f, (float)((incoming ? 1 : -1) * distance * height * 0.035), 0f);

        return ((float)(1 + distance * 0.025), 0f,
            (float)(PeakEnvelope(t) * 10 * height / 1080.0));
    }

    /// <summary>
    /// Parallax cover slide: the incoming frame travels the full width/height on top while the
    /// outgoing frame recedes underneath at 30% of the speed and darkens, with motion blur along
    /// the travel axis peaking mid-move. Uses the resolver's already-eased progress as-is.
    /// </summary>
    private static void RenderSlide(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, int dirX, int dirY)
    {
        // `progress` arrives ALREADY EASED from TransitionResolver.EasedProgress (see the doc
        // comment on Render), so it is the final motion progress and is never re-eased here.
        double t = progress;
        double size = dirX != 0 ? width : height;
        float? angle = dirX != 0 ? 0f : (float)(Math.PI / 2);
        double envelope = PeakEnvelope(t);

        // Opaque base: the fade-from-black side when there is no outgoing frame, and the
        // backing for the incoming frame's soft, motion-blurred leading edge.
        ds.Clear(Black);

        if (outgoing is not null)
        {
            DrawTransformed(ds, outgoing, width, height, 1f,
                (float)(-dirX * width * t * 0.3), (float)(-dirY * height * t * 0.3),
                (float)(envelope * size * 0.01), angle, CanvasEdgeBehavior.Clamp, 1f);
            ds.FillRectangle(new Rect(0, 0, width, height),
                Color.FromArgb((byte)Math.Round(Math.Clamp(t, 0, 1) * 0.35 * 255), 0, 0, 0));
        }

        DrawTransformed(ds, incoming, width, height, 1f,
            (float)(dirX * width * (1.0 - t)), (float)(dirY * height * (1.0 - t)),
            (float)(envelope * size * 0.03), angle, null, 1f);
    }

    /// <summary>
    /// Push transition: outgoing and incoming translate together as a single rigid pair, so the
    /// incoming frame visually shoves the outgoing one off-screen. Outgoing sits at offset
    /// <c>-dir * size * t</c> and incoming at offset <c>dir * size * (1 - t)</c> using the exact
    /// same <c>t</c> for both — at every instant the outgoing frame's trailing edge and the
    /// incoming frame's leading edge land on the same coordinate (<c>size * (1 - t)</c> along the
    /// push axis), so there is never a gap or an overlap between them. A shutter-style motion
    /// blur along the push axis peaks mid-move.
    /// </summary>
    private static void RenderPush(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, int dirX, int dirY) =>
        RenderRigidPair(ds, outgoing, incoming, progress, width, height, dirX, dirY, 0.012);

    private static void RenderRigidPair(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, int dirX, int dirY, double blurFraction)
    {
        (double outOffsetX, double inOffsetX) = PushPairOffsets(progress, dirX, width);
        (double outOffsetY, double inOffsetY) = PushPairOffsets(progress, dirY, height);
        double size = dirX != 0 ? width : height;
        float? angle = dirX != 0 ? 0f : (float)(Math.PI / 2);
        float blur = (float)(PeakEnvelope(progress) * size * blurFraction);

        // Opaque base under the blurred frames (and the fade-from-black side when outgoing is
        // null) so effect-softened edges can never leave transparent pixels in the output.
        ds.Clear(Black);

        if (outgoing is not null)
        {
            // Clamp-extended so its blurred trailing edge reads as continuous image, not a seam.
            DrawTransformed(ds, outgoing, width, height, 1f, (float)outOffsetX, (float)outOffsetY,
                blur, angle, CanvasEdgeBehavior.Clamp, 1f);
        }

        DrawTransformed(ds, incoming, width, height, 1f, (float)inOffsetX, (float)inOffsetY,
            blur, angle, null, 1f);
    }
    /// <summary>
    /// Pure arithmetic for <see cref="RenderPush"/>'s rigid-pair translation along one axis:
    /// outgoing offset is <c>-dir * size * t</c>, incoming offset is <c>dir * size * (1 - t)</c>.
    /// Extracted so the edge-to-edge contact claim (outgoing's trailing edge always meets
    /// incoming's leading edge, for every t and every direction) can be verified with a plain
    /// unit test, with no GPU/Win2D device involved.
    /// </summary>
    internal static (double OutgoingOffset, double IncomingOffset) PushPairOffsets(
        double t, int dir, double size)
    {
        t = Math.Clamp(t, 0, 1);
        double outgoingOffset = -dir * size * t;
        double incomingOffset = dir * size * (1.0 - t);
        return (outgoingOffset, incomingOffset);
    }

    /// <summary>
    /// Feathered directional wipe: incoming is revealed behind a soft gradient edge (6% of the
    /// travel axis) sweeping away from one edge of the frame, like an animated track matte
    /// rather than a hard rectangle. See <see cref="WipeRevealRect"/> for the direction convention.
    /// </summary>
    private static void RenderWipe(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, int dirX, int dirY)
    {
        double t = progress; // already eased by the caller — see the no-double-easing note on Render

        if (outgoing is not null)
        {
            ds.DrawImage(outgoing, new Rect(0, 0, width, height),
                new Rect(0, 0, outgoing.SizeInPixels.Width, outgoing.SizeInPixels.Height));
        }
        else
        {
            ds.Clear(Black);
        }

        double size = dirX != 0 ? width : height;
        double feather = Math.Max(1, size * 0.06);
        double front = t * (size + feather);            // transparent edge of the matte
        double solid = front - feather;                 // fully revealed up to here

        Rect clip = WipeRevealRect(Math.Min(1, front / size), width, height, dirX, dirY);
        if (clip.Width <= 0 || clip.Height <= 0) return;

        Vector2 Along(double d) => dirX > 0 ? new Vector2((float)d, 0)
            : dirX < 0 ? new Vector2((float)(width - d), 0)
            : dirY < 0 ? new Vector2(0, (float)(height - d))
            : new Vector2(0, (float)d);

        using var matte = new CanvasLinearGradientBrush(ds, White, Color.FromArgb(0, 255, 255, 255))
        {
            StartPoint = Along(solid),
            EndPoint = Along(front),
        };
        using (ds.CreateLayer(matte))
        using (ds.CreateLayer(1.0f, clip))
        {
            ds.DrawImage(incoming, new Rect(0, 0, width, height),
                new Rect(0, 0, incoming.SizeInPixels.Width, incoming.SizeInPixels.Height));
        }
    }
    /// <summary>
    /// Computes the axis-aligned reveal rectangle for a directional wipe at progress
    /// <paramref name="t"/>. <paramref name="dirX"/>/<paramref name="dirY"/> indicate which edge
    /// the reveal originates from and grows away from:
    /// <list type="bullet">
    /// <item>(1, 0) — legacy <see cref="TransitionType.Wipe"/>: originates at the left edge, growing right.</item>
    /// <item>(-1, 0) — <see cref="TransitionType.WipeRight"/>: originates at the right edge, growing left.</item>
    /// <item>(0, -1) — <see cref="TransitionType.WipeUp"/>: originates at the bottom edge, growing upward.</item>
    /// <item>(0, 1) — <see cref="TransitionType.WipeDown"/>: originates at the top edge, growing downward.</item>
    /// </list>
    /// Extracted as a pure function so the geometry itself can be unit-tested without a GPU device.
    /// </summary>
    internal static Rect WipeRevealRect(double t, int width, int height, int dirX, int dirY)
    {
        t = Math.Clamp(t, 0, 1);
        double revealW = width * t;
        double revealH = height * t;

        if (dirX > 0) return new Rect(0, 0, revealW, height);
        if (dirX < 0) return new Rect(width - revealW, 0, revealW, height);
        if (dirY < 0) return new Rect(0, height - revealH, width, revealH);
        return new Rect(0, 0, width, revealH); // dirY > 0 (and the dirX==dirY==0 fallback)
    }

    /// <summary>
    /// Continuous push-through: the camera keeps travelling forward — the outgoing frame rushes
    /// toward the lens (to 140%) while the incoming frame arrives from just behind it (85% →
    /// 100%, edge-mirrored so it never shows a border) and resolves over it. Defocus peaks
    /// mid-move (<see cref="PeakEnvelope"/>) so both ends are perfectly sharp.
    /// </summary>
    private static void RenderZoomBlur(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height)
    {
        double t = progress;
        float blur = (float)(PeakEnvelope(t) * 22 * Math.Max(1, height) / 1080.0);

        // Opaque base: fade-from-black side when outgoing is null; backs any blurred edges.
        ds.Clear(Black);

        if (outgoing is not null)
        {
            DrawTransformed(ds, outgoing, width, height, (float)(1 + 0.4 * t), 0, 0,
                blur, null, CanvasEdgeBehavior.Clamp, 1f);
        }

        float weight = (float)Math.Clamp((t - 0.35) / 0.3, 0, 1);
        if (weight > 0)
        {
            DrawTransformed(ds, incoming, width, height, (float)(0.85 + 0.15 * t), 0, 0,
                blur, null, CanvasEdgeBehavior.Mirror, weight);
        }
    }

    /// <summary>
    /// Whip-pan: a <see cref="RenderPush"/>-style rigid pair with heavy directional motion blur
    /// that peaks at the midpoint (<see cref="PeakEnvelope"/>) and is zero at both ends, like a
    /// fast camera whip that is sharp just before and after the snap.
    /// </summary>
    private static void RenderWhipPan(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height, int dirX) =>
        RenderRigidPair(ds, outgoing, incoming, progress, width, height, dirX, 0, 0.045);

    /// <summary>
    /// Draws <paramref name="bitmap"/> scaled into the output with an optional edge extension,
    /// centred scale, translation (in OUTPUT pixels) and Gaussian or directional blur (also in
    /// OUTPUT pixels — compensated for the bitmap's own source→output scale).
    /// </summary>
    private static void DrawTransformed(
        CanvasDrawingSession ds, CanvasBitmap bitmap, int width, int height,
        float scale, float offsetX, float offsetY, float blur, float? blurAngle,
        CanvasEdgeBehavior? edge, float opacity)
    {
        float w = bitmap.SizeInPixels.Width;
        float h = bitmap.SizeInPixels.Height;
        ICanvasImage image = bitmap;
        BorderEffect? border = null;
        Transform2DEffect? transform = null;
        IDisposable? blurEffect = null;
        try
        {
            if (edge is { } extend)
            {
                border = new BorderEffect { Source = bitmap, ExtendX = extend, ExtendY = extend };
                image = border;
            }

            if (scale != 1f || offsetX != 0f || offsetY != 0f)
            {
                transform = new Transform2DEffect
                {
                    Source = image,
                    TransformMatrix = Matrix3x2.CreateScale(scale, new Vector2(w / 2, h / 2)) *
                        Matrix3x2.CreateTranslation(offsetX * w / width, offsetY * h / height),
                };
                image = transform;
            }

            if (blur > 0.25f)
            {
                if (blurAngle is { } angle)
                {
                    bool horizontal = Math.Abs(Math.Sin(angle)) < 0.5;
                    var directional = new DirectionalBlurEffect
                    {
                        Source = image,
                        Angle = angle,
                        BlurAmount = horizontal
                            ? CompensateDirectionalBlurForScale(blur, w, width)
                            : CompensateDirectionalBlurForScale(blur, h, height),
                        BorderMode = EffectBorderMode.Hard,
                    };
                    blurEffect = directional;
                    image = directional;
                }
                else
                {
                    var gaussian = new GaussianBlurEffect
                    {
                        Source = image,
                        BlurAmount = CompensateBlurForScale(blur, w, h, width, height),
                        BorderMode = EffectBorderMode.Hard,
                    };
                    blurEffect = gaussian;
                    image = gaussian;
                }
            }

            ds.DrawImage(image, new Rect(0, 0, width, height), new Rect(0, 0, w, h), opacity);
        }
        finally
        {
            blurEffect?.Dispose();
            transform?.Dispose();
            border?.Dispose();
        }
    }
    /// <summary>
    /// RGB channel-split glitch: a crossfade underneath, with red/blue channel copies of the
    /// incoming frame separated horizontally in opposite directions, plus a handful of horizontal
    /// slices displaced sideways. Both the channel separation and the slice displacement peak at
    /// the transition's midpoint (<see cref="PeakEnvelope"/>) and settle to zero at both ends.
    /// Slice displacement is driven by <see cref="GlitchSliceOffset"/>, a deterministic function
    /// of (slice index, progress) rather than <see cref="Random"/> — export renders every frame
    /// independently (and potentially out of order/on a different pass than the live preview), so
    /// a wall-clock- or instance-seeded RNG would make the glitch look different between preview
    /// and the exported file for the same instant, and could flicker inconsistently across export
    /// re-runs of the same project.
    /// </summary>
    private static void RenderGlitch(
        CanvasDrawingSession ds, CanvasBitmap? outgoing, CanvasBitmap incoming,
        double progress, int width, int height)
    {
        double t = progress;
        double envelope = PeakEnvelope(t);

        // Base crossfade underneath the glitch artifacts.
        RenderCrossFade(ds, outgoing, incoming, t, width, height);

        if (envelope <= 0.0) return;

        var srcRect = new Rect(0, 0,
            incoming.SizeInPixels.Width, incoming.SizeInPixels.Height);
        float channelOffset = (float)(width * 0.03 * envelope);

        using (var redOnly = new ColorMatrixEffect
        {
            Source = incoming,
            ColorMatrix = new Matrix5x4 { M11 = 1, M22 = 0, M33 = 0, M44 = 1 },
        })
        using (var blueOnly = new ColorMatrixEffect
        {
            Source = incoming,
            ColorMatrix = new Matrix5x4 { M11 = 0, M22 = 0, M33 = 1, M44 = 1 },
        })
        {
            ds.DrawImage(redOnly,
                new Rect(channelOffset, 0, width, height), srcRect,
                (float)envelope, CanvasImageInterpolation.Linear, CanvasComposite.Add);
            ds.DrawImage(blueOnly,
                new Rect(-channelOffset, 0, width, height), srcRect,
                (float)envelope, CanvasImageInterpolation.Linear, CanvasComposite.Add);
        }

        // Horizontal slice displacement.
        const int SliceCount = 7;
        double sliceHeight = height / (double)SliceCount;
        double srcSliceHeight = incoming.SizeInPixels.Height / (double)SliceCount;

        for (int i = 0; i < SliceCount; i++)
        {
            // Quantised to 18 steps across the transition: digital glitches jump, they don't glide.
            double offsetFrac = GlitchSliceOffset(i, Math.Floor(t * 18) / 18);
            float offsetX = (float)(offsetFrac * width * 0.06 * envelope);
            if (Math.Abs(offsetX) < 0.5f) continue;

            var sliceSrc = new Rect(0, i * srcSliceHeight,
                incoming.SizeInPixels.Width, srcSliceHeight);
            double destY = i * sliceHeight;
            var sliceDest = new Rect(offsetX, destY, width, sliceHeight);

            // Clip vertically to this slice's band only — the horizontal offset is the whole
            // point of the effect, but it must not smear into neighbouring slices' rows.
            using var layer = ds.CreateLayer(1.0f, new Rect(0, destY, width, sliceHeight));
            ds.DrawImage(incoming, sliceDest, sliceSrc, (float)envelope);
        }
    }

    /// <summary>
    /// Deterministic pseudo-random horizontal displacement fraction (range roughly -1..1) for a
    /// glitch slice, driven only by <paramref name="sliceIndex"/> and <paramref name="progress"/>
    /// — no <see cref="Random"/>, no wall-clock seed. The same (slice, progress) pair always
    /// produces the same result, which <see cref="RenderGlitch"/>'s doc comment explains is
    /// required so preview and export render identically for the same instant.
    /// </summary>
    internal static double GlitchSliceOffset(int sliceIndex, double progress)
    {
        unchecked
        {
            // Knuth multiplicative hash of the slice index gives a stable per-slice phase.
            uint hash = (uint)sliceIndex * 2654435761u;
            double phase = (hash % 997) / 997.0;
            double direction = (sliceIndex % 2 == 0) ? 1.0 : -1.0;
            return direction * Math.Sin((progress * 3.0 + phase) * Math.PI * 2.0);
        }
    }

    /// <summary>
    /// Computes the isotropic blur "amount" to apply in <paramref name="bitmapWidth"/> x
    /// <paramref name="bitmapHeight"/> source-pixel space so that, once scaled into an
    /// <paramref name="outputWidth"/> x <paramref name="outputHeight"/> destination via
    /// <see cref="CanvasDrawingSession.DrawImage(Microsoft.Graphics.Canvas.Effects.ICanvasImage,Rect,Rect,float)"/>'s
    /// dest/src <see cref="Rect"/> overload, the blur radius measures approximately
    /// <paramref name="desiredOutputBlur"/> pixels in OUTPUT space — regardless of the bitmap's
    /// own resolution. A text slide renders at project resolution while a video frame renders at
    /// its own source resolution; blurring each in its own native pixel space and then relying on
    /// the dest/src scale to bring it into the shared output frame (as every effect here must,
    /// since the two inputs can be different sizes) otherwise divides the *effective* output blur
    /// by that input's own source→output scale factor, so the same nominal "blur amount" looks
    /// wildly different on each side of the transition. Clamped to 250 (Direct2D's accepted
    /// maximum for both Gaussian and directional blur radii) so an extreme downscale (a large
    /// source into a tiny output) can't overflow the effect's valid range.
    /// </summary>
    internal static float CompensateBlurForScale(
        float desiredOutputBlur, double bitmapWidth, double bitmapHeight,
        int outputWidth, int outputHeight)
    {
        if (bitmapWidth <= 0 || bitmapHeight <= 0) return desiredOutputBlur;

        double scaleX = outputWidth / bitmapWidth;
        double scaleY = outputHeight / bitmapHeight;
        double scale = Math.Sqrt(scaleX * scaleY);
        if (scale <= 0) return desiredOutputBlur;

        return Math.Clamp((float)(desiredOutputBlur / scale), 0f, 250f);
    }

    /// <summary>
    /// Same source→output normalisation as <see cref="CompensateBlurForScale"/>, but for a 1-D
    /// directional blur along a single axis (<see cref="RenderWhipPan"/>'s horizontal motion
    /// blur) — only that axis's scale factor matters, not the geometric mean of both.
    /// </summary>
    internal static float CompensateDirectionalBlurForScale(
        float desiredOutputBlur, double bitmapWidth, int outputWidth)
    {
        if (bitmapWidth <= 0) return desiredOutputBlur;

        double scaleX = outputWidth / bitmapWidth;
        if (scaleX <= 0) return desiredOutputBlur;

        return Math.Clamp((float)(desiredOutputBlur / scaleX), 0f, 250f);
    }

    /// <summary>
    /// Unimodal shaping curve for effect-intensity envelopes (blur radius, glitch strength): 0 at
    /// t=0 and t=1, 1 at t=0.5. This shapes an effect's own identity, not overall
    /// crossfade/motion progress — <paramref name="t"/> itself must still be used unshaped for
    /// any positional/opacity blend (see the no-double-easing note on <see cref="Render"/>).
    /// </summary>
    internal static double PeakEnvelope(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return 4.0 * t * (1.0 - t);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _deviceLostGuard.Dispose();
        GC.SuppressFinalize(this);
    }
}
