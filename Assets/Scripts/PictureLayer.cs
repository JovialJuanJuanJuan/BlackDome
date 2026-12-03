using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Remembers one background picture's authored size and tint, so a transition can drift and dim
/// it during a handover and still leave it exactly as the artist set it up. Added automatically
/// the first time a picture is transitioned, the same way ExpressionSprite is for the sprites.
/// </summary>
[DisallowMultipleComponent]
public class PictureLayer : MonoBehaviour
{
    CanvasGroup group;
    Vector3 baseScale = Vector3.one;
    Graphic[] graphics;
    Color[] baseColors;
    float brightness = 1f;
    bool captured;

    public CanvasGroup Group
    {
        get
        {
            Capture();
            return group;
        }
    }

    /// <summary>Opacity of the whole picture, kept on a canvas group so the tint stays authored.</summary>
    public float Alpha
    {
        get
        {
            Capture();
            return group.alpha;
        }
        set
        {
            Capture();
            group.alpha = Mathf.Clamp01(value);
        }
    }

    /// <summary>How dim the picture currently is (1 = authored tint).</summary>
    public float Brightness
    {
        get { return brightness; }
    }

    /// <summary>Scales the picture relative to its authored size (1 = untouched).</summary>
    public void SetScale(float multiplier)
    {
        Capture();
        transform.localScale = baseScale * multiplier;
    }

    /// <summary>
    /// Dims the picture by multiplying its authored tint, which is how a shot sinks into shadow
    /// as it gives way (1 = untouched, 0 = black).
    /// </summary>
    public void SetBrightness(float multiplier)
    {
        Capture();

        brightness = Mathf.Clamp01(multiplier);

        for (int i = 0; i < graphics.Length; i++)
        {
            if (graphics[i] == null)
                continue;

            Color color = baseColors[i];
            color.r *= brightness;
            color.g *= brightness;
            color.b *= brightness;
            graphics[i].color = color;
        }
    }

    /// <summary>Puts the picture back to its authored size and tint.</summary>
    public void Restore()
    {
        Capture();

        transform.localScale = baseScale;
        brightness = 1f;

        for (int i = 0; i < graphics.Length; i++)
        {
            if (graphics[i] != null)
                graphics[i].color = baseColors[i];
        }
    }

    void Capture()
    {
        if (captured)
            return;

        baseScale = transform.localScale;

        graphics = GetComponentsInChildren<Graphic>(true);
        baseColors = new Color[graphics.Length];
        for (int i = 0; i < graphics.Length; i++)
            baseColors[i] = graphics[i] != null ? graphics[i].color : Color.white;

        group = GetComponent<CanvasGroup>();
        if (group == null)
            group = gameObject.AddComponent<CanvasGroup>();

        captured = true;
    }

    public static PictureLayer For(GameObject target)
    {
        if (target == null)
            return null;

        PictureLayer layer = target.GetComponent<PictureLayer>();
        if (layer == null)
            layer = target.AddComponent<PictureLayer>();

        return layer;
    }
}
