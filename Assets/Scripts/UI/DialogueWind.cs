using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The wind that runs while the line is fast-forwarding: horizontal streaks with soft tails
/// raking across the scene, over the art and under the dialogue card.
///
/// They are deliberately flat, not tilted: a speed line reads as motion because of its tail and
/// its speed, not its angle. The tails are a tiny generated gradient texture, so each streak fades
/// out behind its bright head instead of ending in a hard cut, and a slight vertical drift keeps
/// the row from looking like a static pattern.
///
/// It is built the first time fast-forward is used, so a reader who never touches it pays nothing
/// for it, and it fades in and out rather than switching on and off. Everything runs on unscaled
/// time, like the rest of the dialogue interface.
/// </summary>
[DisallowMultipleComponent]
public sealed class DialogueWind : MonoBehaviour
{
    private const int ThinCount = 30;
    private const int GustCount = 6;
    private const float FadeIn = 0.10f;
    private const float FadeOut = 0.20f;

    private sealed class Streak
    {
        public RectTransform rect;
        public Image image;
        public float x;
        public float baseY;
        public float amplitude;
        public float frequency;
        public float phase;
        public float length;
        public float speed;
        public float alpha;
    }

    private readonly List<Streak> streaks = new List<Streak>();

    private RectTransform host;
    private RectTransform card;
    private RectTransform layer;
    private Sprite trail;
    private Texture2D trailTexture;
    private float intensity;
    private bool target;
    private bool built;

    /// <summary>
    /// <paramref name="canvasRoot"/> stretches the wind across the whole screen;
    /// <paramref name="cardRect"/> is only used to place the layer behind the dialogue card.
    /// </summary>
    public void Initialize(RectTransform canvasRoot, RectTransform cardRect)
    {
        host = canvasRoot;
        card = cardRect;
    }

    public void SetActive(bool on)
    {
        target = on;
    }

    private void Update()
    {
        if (!built)
        {
            if (!target)
            {
                return;
            }

            Build();
        }

        float delta = Time.unscaledDeltaTime;

        if (delta <= 0f)
        {
            return;
        }

        intensity = Mathf.MoveTowards(intensity, target ? 1f : 0f, delta / (target ? FadeIn : FadeOut));

        if (layer == null)
        {
            return;
        }

        bool show = intensity > 0.002f;

        if (layer.gameObject.activeSelf != show)
        {
            layer.gameObject.SetActive(show);
        }

        if (!show)
        {
            return;
        }

        float width = layer.rect.width;
        float now = Time.unscaledTime;

        for (int i = 0; i < streaks.Count; i++)
        {
            Streak streak = streaks[i];

            streak.x -= streak.speed * delta;

            if (streak.x + streak.length < -80f)
            {
                streak.x = width + Random.Range(0f, 600f);
                streak.baseY = Random.Range(30f, Mathf.Max(90f, layer.rect.height - 30f));
            }

            float y = streak.baseY + Mathf.Sin(now * streak.frequency + streak.phase) * streak.amplitude;
            streak.rect.anchoredPosition = new Vector2(streak.x, y);

            float shimmer = 0.82f + 0.18f * Mathf.Sin(now * (6f + streak.frequency) + streak.phase);
            Color color = streak.image.color;
            color.a = streak.alpha * intensity * shimmer;
            streak.image.color = color;
        }
    }

    private void OnDestroy()
    {
        if (trail != null)
        {
            Destroy(trail);
        }

        if (trailTexture != null)
        {
            Destroy(trailTexture);
        }
    }

    private void Build()
    {
        built = true;

        if (host == null)
        {
            return;
        }

        var layerObject = new GameObject("DialogueFX_Wind", typeof(RectTransform));
        layer = (RectTransform)layerObject.transform;
        layer.SetParent(host, false);
        layer.anchorMin = Vector2.zero;
        layer.anchorMax = Vector2.one;
        layer.offsetMin = Vector2.zero;
        layer.offsetMax = Vector2.zero;
        layer.localScale = Vector3.one;
        layer.localRotation = Quaternion.identity;

        // Sits just behind the dialogue card's group, so the wind crosses the art instead of the
        // type, and never covers a choice plate.
        Transform top = card;

        while (top != null && top.parent != null && top.parent != host)
        {
            top = top.parent;
        }

        if (top != null && top.parent == host && top != layer)
        {
            layer.SetSiblingIndex(top.GetSiblingIndex());
        }

        trail = CreateTrail();

        float width = layer.rect.width > 4f ? layer.rect.width : 1920f;
        float height = layer.rect.height > 4f ? layer.rect.height : 1080f;

        for (int i = 0; i < ThinCount; i++)
        {
            Add(
                width,
                height,
                Random.Range(90f, 430f),
                Random.Range(1.2f, 2.8f),
                Random.Range(0.10f, 0.26f),
                Random.Range(2400f, 5200f));
        }

        for (int i = 0; i < GustCount; i++)
        {
            Add(
                width,
                height,
                Random.Range(320f, 820f),
                Random.Range(6f, 14f),
                Random.Range(0.025f, 0.045f),
                Random.Range(1200f, 2200f));
        }
    }

    /// <summary>
    /// A one-row gradient: solid at the head (the left end), transparent at the tail, so a streak
    /// looks like it is being dragged through the air instead of drawn with a ruler.
    /// </summary>
    private Sprite CreateTrail()
    {
        const int width = 64;

        trailTexture = new Texture2D(width, 1, TextureFormat.RGBA32, false);
        trailTexture.wrapMode = TextureWrapMode.Clamp;
        trailTexture.filterMode = FilterMode.Bilinear;

        for (int x = 0; x < width; x++)
        {
            float t = x / (float)(width - 1);
            float alpha = 1f - t;
            alpha *= alpha;

            trailTexture.SetPixel(x, 0, new Color(1f, 1f, 1f, alpha));
        }

        trailTexture.Apply();

        return Sprite.Create(
            trailTexture,
            new Rect(0f, 0f, width, 1f),
            new Vector2(0f, 0.5f),
            100f,
            0,
            SpriteMeshType.FullRect);
    }

    private void Add(float width, float height, float length, float thickness, float alpha, float speed)
    {
        var streakObject = new GameObject("Streak", typeof(RectTransform));
        RectTransform rect = (RectTransform)streakObject.transform;
        rect.SetParent(layer, false);
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(0f, 0f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.sizeDelta = new Vector2(length, thickness);
        rect.localRotation = Quaternion.identity;

        Vector2 start = new Vector2(Random.Range(-length, width), Random.Range(40f, height - 40f));
        rect.anchoredPosition = start;

        Image image = streakObject.AddComponent<Image>();
        image.sprite = trail;
        image.type = Image.Type.Simple;
        image.preserveAspect = false;
        image.color = new Color(1f, 1f, 1f, 0f);
        image.raycastTarget = false;

        streaks.Add(new Streak
        {
            rect = rect,
            image = image,
            x = start.x,
            baseY = start.y,
            amplitude = Random.Range(0.5f, 2.6f),
            frequency = Random.Range(1.6f, 4.2f),
            phase = Random.Range(0f, Mathf.PI * 2f),
            length = length,
            speed = speed,
            alpha = alpha,
        });
    }
}
