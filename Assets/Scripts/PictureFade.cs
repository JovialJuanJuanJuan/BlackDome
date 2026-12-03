using System.Collections;
using UnityEngine;

/// <summary>
/// Background-picture transitions for the visual novel.
///
/// A scene change here is not a plain opacity fade. The shot that is leaving drifts slowly closer,
/// as though the camera is moving past it, and sinks into shadow, while the next shot is already
/// waiting underneath and comes out of that shadow as the one above gives way. Both sides run on
/// the same soft curve, which holds each image at both ends and moves quickly through the middle,
/// so the handover reads as a settle rather than a slide.
///
/// The stack is authored top-down (Picture1 over Picture2 over Picture3...), so fading one picture
/// out only ever reveals the one beneath it, and finally the scene's own background.
/// </summary>
public static class PictureFade
{
    /// <summary>How long a shot takes to give way to the one beneath it.</summary>
    public const float DissolveOutDuration = 1.4f;

    /// <summary>How long a shot takes to rise back into place.</summary>
    public const float RevealInDuration = 1.15f;

    // The leaving shot drifts this much closer, which reads as the camera moving past it into the
    // next scene. It only ever grows, never shrinks, so a picture can never show past its frame.
    const float DriftOut = 0.035f;

    // How far a shot dims at the handover. Mid-transition both images are partly visible, and a
    // beat of darkness under the change keeps them from fighting, which suits the game's mood.
    const float DipBrightness = 0.62f;

    /// <summary>
    /// Gives way to whatever lies underneath, switching the picture off once it is gone.
    /// Pass false to leave it on screen at zero opacity, ready to be revealed again.
    /// </summary>
    public static IEnumerator DissolveOut(GameObject picture, bool deactivate = true)
    {
        return Fade(picture, 0f, DissolveOutDuration, deactivate);
    }

    /// <summary>
    /// Brings a picture back up out of shadow, from wherever its current opacity is.
    /// </summary>
    public static IEnumerator RevealIn(GameObject picture)
    {
        return Fade(picture, 1f, RevealInDuration, false);
    }

    /// <summary>
    /// The one transition: moves a picture to <paramref name="targetAlpha"/> on the shared curve,
    /// dimming and drifting it along the way.
    /// </summary>
    public static IEnumerator Fade(GameObject picture, float targetAlpha, float duration, bool deactivate)
    {
        if (picture == null)
            yield break;

        targetAlpha = Mathf.Clamp01(targetAlpha);
        bool arriving = targetAlpha > 0f;

        PictureLayer layer = PictureLayer.For(picture);

        if (arriving)
        {
            // A picture that was switched off comes back from nothing; one still on screen carries
            // on from where it is, so a fade picked up mid-way never jumps.
            if (!picture.activeSelf)
                layer.Alpha = 0f;

            picture.SetActive(true);
        }

        float startAlpha = layer.Alpha;

        // Appearing from nothing means it comes out of the shadow; otherwise it keeps the light
        // level it already has.
        float startBrightness = arriving && startAlpha <= 0.001f
            ? DipBrightness
            : layer.Brightness;

        float endBrightness = arriving ? 1f : DipBrightness;

        if (duration > 0f)
        {
            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                float eased = Ease(elapsed / duration);

                layer.Alpha = Mathf.Lerp(startAlpha, targetAlpha, eased);
                layer.SetBrightness(Mathf.Lerp(startBrightness, endBrightness, eased));

                // Only the shot on its way out moves: it drifts toward the viewer as it leaves.
                if (!arriving)
                    layer.SetScale(1f + DriftOut * eased);

                yield return null;
            }
        }

        layer.Alpha = targetAlpha;

        // The motion belongs to the transition, not to the image, so it is put back to its
        // authored size and tint and the next handover starts from a clean state.
        layer.Restore();

        if (deactivate && targetAlpha <= 0f)
            picture.SetActive(false);
    }

    /// <summary>
    /// The shared timing curve (smoothstep). Public because scene scripts sometimes fade sprites
    /// alongside a picture, and they should move on the same beat as it does.
    /// </summary>
    public static float Ease(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }
}
