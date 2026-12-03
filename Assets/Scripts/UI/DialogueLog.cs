using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// The scene's backlog, the History/Log entry every visual novel puts in its quick menu: a
/// full-screen sheet holding every line the box has shown, newest at the bottom, scrolled with the
/// keyboard, a pad or the mouse wheel and closed with Escape or the pad's back button.
///
/// It is cut from the same slabs as the pause poster and the dialogue card: a slate shadow, a pale
/// cut edge, a near-black face, a white name tag carrying black type and a giant ghosted word
/// behind the lines. It moves the way the rest of the interface moves, too: the sheet snaps in on
/// an ease-out, content follows a beat later, a page turn flashes the type, and the scroll thumb
/// glides to its new place.
///
/// It watches nothing itself. <see cref="DialogueTools"/> hands it each new line, and the sheet is
/// built the first time it is opened, so a scene that never opens it pays nothing.
/// </summary>
[DisallowMultipleComponent]
public sealed class DialogueLog : MonoBehaviour
{
    /// <summary>How many lines are kept. Old ones fall off the top, like any other backlog.</summary>
    private const int EntryLimit = 250;

    /// <summary>Lines shown on one page. Four full blocks fit the sheet at a readable size.</summary>
    private const int EntriesPerPage = 4;

    private const float OpenTime = 0.22f;
    private const float CloseTime = 0.16f;
    private const float PageFlashTime = 0.22f;
    private const float ScrollRepeatDelay = 0.36f;
    private const float ScrollRepeatRate = 0.075f;
    private const float CloseGuardTime = 0.25f;

    /// <summary>Height of the scroll track, in canvas units. It matches the entries area.</summary>
    private const float TrackHeight = 610f;

    // The sheet is the darkest surface in the interface, as the dialogue card is: near-black,
    // fully opaque, with the art only showing around it through the backdrop.
    private static readonly Color BackdropColor = new Color(0.0015f, 0.0015f, 0.002f, 0.96f);
    private static readonly Color WindowFace = new Color(0.004f, 0.004f, 0.005f, 1f);
    private static readonly Color WindowEdge = new Color(0.93f, 0.93f, 0.94f, 0.92f);
    private static readonly Color WindowShadow = new Color(0.05f, 0.05f, 0.055f, 0.5f);
    private static readonly Color TagFace = new Color(0.94f, 0.94f, 0.95f, 1f);
    private static readonly Color TagInk = new Color(0.05f, 0.05f, 0.05f, 1f);
    private static readonly Color BodyInk = new Color(0.94f, 0.94f, 0.95f, 1f);
    private static readonly Color PageInk = new Color(0.78f, 0.78f, 0.80f, 1f);
    private static readonly Color HintInk = new Color(1f, 1f, 1f, 0.42f);

    private sealed class Entry
    {
        public string speaker;
        public string body;
    }

    private static readonly List<Entry> history = new List<Entry>();
    private static DialogueLog instance;

    private static TMP_FontAsset logFont;

    private RectTransform host;
    private RectTransform root;
    private RectTransform window;
    private RectTransform bodyRect;
    private RectTransform thumb;
    private CanvasGroup group;
    private TMP_Text bodyLabel;
    private TMP_Text pageLabel;
    private TMP_Text footerLabel;

    private Vector2 windowHome;
    private Vector2 bodyHome;

    private bool built;
    private bool open;
    private float openAmount;
    private float flash;
    private int offset;
    private int heldDirection;
    private float repeatClock;
    private float wheelAccumulator;
    private float suppressPauseUntil;
    private int countedLines;

    private float thumbY;
    private float thumbHeight;
    private float thumbTargetY;
    private float thumbTargetHeight;

    /// <summary>True while the backlog sheet is covering the game.</summary>
    public static bool IsOpen
    {
        get { return instance != null && instance.open; }
    }

    /// <summary>
    /// The log owns the menu keys while it is up, and for a moment after it closes, so the same
    /// Escape or B that puts it away cannot also open the pause menu.
    /// </summary>
    public static bool SuppressPause
    {
        get
        {
            return instance != null
                && (instance.open || Time.unscaledTime < instance.suppressPauseUntil);
        }
    }

    /// <summary>A new scene starts a new log; it does not inherit the last scene's lines.</summary>
    public static void ClearHistory()
    {
        history.Clear();
    }

    /// <summary>Adds a line the box has just shown. Consecutive repeats are folded together.</summary>
    public static void Record(string speaker, string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        string trimmedSpeaker = speaker != null ? speaker.Trim() : string.Empty;
        string trimmedBody = body.Trim();

        int last = history.Count - 1;
        if (last >= 0
            && string.Equals(history[last].speaker, trimmedSpeaker, System.StringComparison.Ordinal)
            && string.Equals(history[last].body, trimmedBody, System.StringComparison.Ordinal))
        {
            return;
        }

        history.Add(new Entry { speaker = trimmedSpeaker, body = trimmedBody });

        if (history.Count > EntryLimit)
        {
            history.RemoveAt(0);
        }
    }

    public static void OpenLog()
    {
        if (instance != null)
        {
            instance.Open();
        }
    }

    public void Initialize(RectTransform hostRect, TMP_FontAsset font)
    {
        instance = this;
        host = hostRect;
        logFont = font;
    }

    private void OnDestroy()
    {
        if (instance == this)
        {
            instance = null;
        }
    }

    // ---------------------------------------------------------------- update

    private void Update()
    {
        if (!built)
        {
            if (LogKeyPressedThisFrame() && CanOpen())
            {
                Open();
            }

            return;
        }

        if (!open)
        {
            if (openAmount > 0f)
            {
                Animate();
            }
            else if (LogKeyPressedThisFrame() && CanOpen())
            {
                Open();
            }

            return;
        }

        // A menu opened from elsewhere still puts the log away cleanly.
        if (SaveMenuUI.Instance != null && SaveMenuUI.Instance.IsOpen)
        {
            Close();
            Animate();
            return;
        }

        if (LogKeyPressedThisFrame() || EscapePressedThisFrame() || PadBackPressedThisFrame())
        {
            Close();
            Animate();
            return;
        }

        // A scene that types on its own can add lines while the sheet is up.
        if (history.Count != countedLines)
        {
            bool wasAtTheEnd = offset >= countedLines - EntriesPerPage;
            Refresh(toNewest: wasAtTheEnd);
        }

        KeyboardPages();
        MouseWheel();
        ScrollKeys();
        KeepOnTop();
        Animate();
    }

    private bool CanOpen()
    {
        if (host == null)
        {
            return false;
        }

        return SaveMenuUI.Instance == null || !SaveMenuUI.Instance.IsOpen;
    }

    public void Open()
    {
        if (!CanOpen())
        {
            return;
        }

        Build();

        open = true;
        suppressPauseUntil = Time.unscaledTime + CloseGuardTime;

        group.blocksRaycasts = true;
        group.interactable = true;

        KeepOnTop();
        offset = Mathf.Max(0, history.Count - EntriesPerPage);
        flash = 0f;

        Refresh(toNewest: true);

        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }

        Animate();
    }

    public void Close()
    {
        if (!open)
        {
            return;
        }

        open = false;
        suppressPauseUntil = Time.unscaledTime + CloseGuardTime;

        if (group != null)
        {
            group.blocksRaycasts = false;
            group.interactable = false;
        }
    }

    private void KeepOnTop()
    {
        if (root != null && root.parent != null && root.GetSiblingIndex() != root.parent.childCount - 1)
        {
            root.SetAsLastSibling();
        }
    }

    /// <summary>
    /// The sheet's motion: a fast ease-out pop for the window, the content arriving a beat later,
    /// a page-turn flash, and a scroll thumb that glides instead of jumping. Everything runs on
    /// unscaled time so it still moves if the game is paused behind it.
    /// </summary>
    private void Animate()
    {
        float target = open ? 1f : 0f;
        float duration = open ? OpenTime : CloseTime;

        openAmount = Mathf.MoveTowards(openAmount, target, Time.unscaledDeltaTime / duration);

        float eased = 1f - Mathf.Pow(1f - openAmount, 3f);

        group.alpha = Mathf.Clamp01(openAmount * 1.12f);

        window.localScale = Vector3.one * Mathf.LerpUnclamped(0.972f, 1f, eased);
        window.anchoredPosition = windowHome + new Vector2(0f, Mathf.LerpUnclamped(-16f, 0f, eased));

        flash = Mathf.MoveTowards(flash, 0f, Time.unscaledDeltaTime / PageFlashTime);

        float reveal = Mathf.Clamp01((eased - 0.24f) / 0.76f);
        float content = reveal * (1f - 0.82f * flash);

        bodyLabel.color = new Color(BodyInk.r, BodyInk.g, BodyInk.b, content);
        pageLabel.color = new Color(PageInk.r, PageInk.g, PageInk.b, content * 0.95f);
        pageLabel.rectTransform.localScale = Vector3.one * (1f + 0.06f * flash);

        bodyRect.anchoredPosition = bodyHome + new Vector2(7f * flash, 0f);

        thumbY = Mathf.Lerp(thumbY, thumbTargetY, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.07f));
        thumbHeight = Mathf.Lerp(thumbHeight, thumbTargetHeight, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.07f));

        if (thumb != null)
        {
            thumb.anchoredPosition = new Vector2(thumb.anchoredPosition.x, thumbY);
            thumb.sizeDelta = new Vector2(0f, thumbHeight);
        }

        if (!open && openAmount <= 0f)
        {
            group.alpha = 0f;
        }
    }

    // ---------------------------------------------------------------- content

    private void Refresh(bool toNewest = false)
    {
        int count = history.Count;

        if (toNewest)
        {
            offset = Mathf.Max(0, count - EntriesPerPage);
        }

        offset = Mathf.Clamp(offset, 0, Mathf.Max(0, count - EntriesPerPage));

        if (count == 0)
        {
            bodyLabel.text = "Nothing has been said yet.";
            pageLabel.text = string.Empty;
            countedLines = 0;
            UpdateFooter();
            UpdateScrollThumb();
            return;
        }

        int first = Mathf.Clamp(offset, 0, Mathf.Max(0, count - 1));
        int last = Mathf.Min(count, first + EntriesPerPage);

        var builder = new StringBuilder();

        for (int i = first; i < last; i++)
        {
            Entry entry = history[i];

            if (!string.IsNullOrEmpty(entry.speaker))
            {
                Color accent = DialogueBoxUI.AccentFor(entry.speaker);
                builder.Append("<color=#")
                    .Append(ColorUtility.ToHtmlStringRGB(accent))
                    .Append("><b>")
                    .Append(entry.speaker.ToUpperInvariant())
                    .Append("</b></color>\n");
                builder.Append(entry.body);
            }
            else
            {
                builder.Append("<i>").Append(entry.body).Append("</i>");
            }

            if (i < last - 1)
            {
                builder.Append("\n\n");
            }
        }

        bodyLabel.text = builder.ToString();

        int pages = Mathf.Max(1, Mathf.CeilToInt(count / (float)EntriesPerPage));
        int page = Mathf.Clamp((last - 1) / EntriesPerPage + 1, 1, pages);
        pageLabel.text = "PAGE " + page + " / " + pages;

        countedLines = count;
        UpdateFooter();
        UpdateScrollThumb();
    }

    private void UpdateFooter()
    {
        if (footerLabel == null)
        {
            return;
        }

        footerLabel.text = InputNavigation.GamepadInUse
            ? "UP / DOWN  SCROLL        B  CLOSE"
            : "UP / DOWN  SCROLL        ESC  CLOSE";
    }

    /// <summary>Places the scroll thumb from the visible window and fades it out on a short log.</summary>
    private void UpdateScrollThumb()
    {
        int count = history.Count;
        bool scrollable = count > EntriesPerPage;

        thumbHeight = Mathf.Max(thumbHeight, 0.01f);

        if (!scrollable)
        {
            thumbTargetY = 0f;
            thumbTargetHeight = TrackHeight;
        }
        else
        {
            float view = EntriesPerPage / (float)count;
            thumbTargetHeight = Mathf.Max(34f, TrackHeight * view);

            int maxOffset = Mathf.Max(1, count - EntriesPerPage);
            float fraction = Mathf.Clamp01(offset / (float)maxOffset);
            thumbTargetY = -fraction * (TrackHeight - thumbTargetHeight);
        }

        if (thumb != null)
        {
            thumb.gameObject.SetActive(scrollable);
        }
    }

    private void Scroll(int amount)
    {
        if (amount == 0 || history.Count == 0)
        {
            return;
        }

        int previous = offset;
        offset = Mathf.Clamp(offset + amount, 0, Mathf.Max(0, history.Count - EntriesPerPage));

        if (offset != previous)
        {
            flash = 1f;
            Refresh();
        }
    }

    // ---------------------------------------------------------------- input

    private void ScrollKeys()
    {
        int direction = ScrollDirection();

        if (direction == 0)
        {
            heldDirection = 0;
            repeatClock = 0f;
            return;
        }

        if (direction != heldDirection)
        {
            heldDirection = direction;
            repeatClock = -ScrollRepeatDelay;
            Scroll(direction);
            return;
        }

        repeatClock += Time.unscaledDeltaTime;
        if (repeatClock >= ScrollRepeatRate)
        {
            repeatClock = 0f;
            Scroll(direction);
        }
    }

    private void KeyboardPages()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null)
        {
            return;
        }

        if (keyboard.pageUpKey.wasPressedThisFrame)
        {
            Scroll(-EntriesPerPage);
        }

        if (keyboard.pageDownKey.wasPressedThisFrame)
        {
            Scroll(EntriesPerPage);
        }
#endif
    }

    private void MouseWheel()
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse == null)
        {
            return;
        }

        // One notch is one page-turn flash, whether the platform reports 1 or 120.
        wheelAccumulator += mouse.scroll.ReadValue().y;

        if (Mathf.Abs(wheelAccumulator) >= 0.5f)
        {
            Scroll(wheelAccumulator > 0f ? -1 : 1);
            wheelAccumulator = 0f;
        }
#endif
    }

    private static int ScrollDirection()
    {
#if ENABLE_INPUT_SYSTEM
        Gamepad gamepad = Gamepad.current;
        if (gamepad != null)
        {
            float stickY = gamepad.leftStick.ReadValue().y;

            if (gamepad.dpad.down.isPressed || stickY < -0.5f)
            {
                return 1;
            }

            if (gamepad.dpad.up.isPressed || stickY > 0.5f)
            {
                return -1;
            }
        }

        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.downArrowKey.isPressed)
            {
                return 1;
            }

            if (keyboard.upArrowKey.isPressed)
            {
                return -1;
            }
        }
#else
        if (Input.GetKey(KeyCode.DownArrow))
        {
            return 1;
        }

        if (Input.GetKey(KeyCode.UpArrow))
        {
            return -1;
        }
#endif

        return 0;
    }

    private static bool LogKeyPressedThisFrame()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && (keyboard.tabKey.wasPressedThisFrame || keyboard.lKey.wasPressedThisFrame))
        {
            return true;
        }

        Gamepad gamepad = Gamepad.current;
        return gamepad != null && gamepad.selectButton.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.L);
#endif
    }

    private static bool EscapePressedThisFrame()
    {
#if ENABLE_INPUT_SYSTEM
        return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Escape);
#endif
    }

    private static bool PadBackPressedThisFrame()
    {
#if ENABLE_INPUT_SYSTEM
        Gamepad gamepad = Gamepad.current;
        return gamepad != null
            && (gamepad.buttonEast.wasPressedThisFrame || gamepad.startButton.wasPressedThisFrame);
#else
        return Input.GetKeyDown(KeyCode.JoystickButton1);
#endif
    }

    // ---------------------------------------------------------------- build

    private void Build()
    {
        if (built || host == null)
        {
            return;
        }

        built = true;

        root = CreateRect(host, "DialogueFX_Log");
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = Vector2.zero;
        root.offsetMax = Vector2.zero;

        group = root.gameObject.AddComponent<CanvasGroup>();
        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;

        BuildBackdrop();
        BuildWindow();
    }

    private void BuildBackdrop()
    {
        RectTransform backdropRect = CreateRect(root, "Backdrop");
        backdropRect.anchorMin = Vector2.zero;
        backdropRect.anchorMax = Vector2.one;
        backdropRect.offsetMin = Vector2.zero;
        backdropRect.offsetMax = Vector2.zero;

        Image backdrop = backdropRect.gameObject.AddComponent<Image>();
        backdrop.color = BackdropColor;
        backdrop.raycastTarget = true;

        Button clickOut = backdropRect.gameObject.AddComponent<Button>();
        clickOut.targetGraphic = backdrop;
        clickOut.transition = Selectable.Transition.None;
        clickOut.navigation = NoNavigation();
        clickOut.onClick.AddListener(Close);
    }

    private void BuildWindow()
    {
        window = CreateRect(root, "Window");
        window.anchorMin = new Vector2(0.5f, 0.5f);
        window.anchorMax = new Vector2(0.5f, 0.5f);
        window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1560f, 860f);
        window.anchoredPosition = Vector2.zero;
        windowHome = window.anchoredPosition;

        // The pause poster's construction: a slate shadow, a pale cut edge, a near-black face.
        CreateSlab(window, "Shadow", WindowShadow, new Vector2(24f, 24f), new Vector2(10f, 10f), 40f);
        CreateSlab(window, "Edge", WindowEdge, Vector2.zero, Vector2.zero, 40f);
        CreateSlab(window, "Face", WindowFace, new Vector2(3f, 3f), Vector2.zero, 40f);

        // Clicks on the sheet itself must not fall through to the backdrop, which closes it.
        SkewedPanel face = window.Find("Face").GetComponent<SkewedPanel>();
        if (face != null)
        {
            face.raycastTarget = true;
        }

        RectTransform rule = CreateRect(window, "TopRule");
        rule.anchorMin = new Vector2(0f, 1f);
        rule.anchorMax = new Vector2(1f, 1f);
        rule.pivot = new Vector2(0.5f, 1f);
        rule.offsetMin = new Vector2(0f, -4f);
        rule.offsetMax = new Vector2(0f, 0f);

        Image ruleImage = rule.gameObject.AddComponent<Image>();
        ruleImage.color = new Color(1f, 1f, 1f, 0.92f);
        ruleImage.raycastTarget = false;

        BuildWatermark();
        BuildHeader();
        BuildEntries();
        BuildScrollTrack();
        BuildFooter();
        BuildClosePlate();
    }

    /// <summary>
    /// The giant ghosted word behind the lines, tilted a few degrees the way the pause poster's
    /// headline is. At four percent it is texture, not text.
    /// </summary>
    private void BuildWatermark()
    {
        RectTransform rect = CreateRect(window, "Watermark");
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(900f, 260f);
        rect.anchoredPosition = new Vector2(-58f, 96f);
        rect.localRotation = Quaternion.Euler(0f, 0f, -5f);

        TMP_Text mark = rect.gameObject.AddComponent<TextMeshProUGUI>();
        mark.font = logFont;
        mark.text = "LOG";
        mark.fontSize = 210f;
        mark.enableAutoSizing = false;
        mark.fontStyle = FontStyles.Bold;
        mark.alignment = TextAlignmentOptions.BottomRight;
        mark.characterSpacing = 12f;
        mark.color = new Color(1f, 1f, 1f, 0.028f);
        mark.raycastTarget = false;
        mark.textWrappingMode = TextWrappingModes.NoWrap;
    }

    /// <summary>The white tag carrying black type, resting on the sheet's top edge.</summary>
    private void BuildHeader()
    {
        RectTransform tagRect = CreateRect(window, "TitleTag");
        tagRect.anchorMin = new Vector2(0f, 1f);
        tagRect.anchorMax = new Vector2(0f, 1f);
        tagRect.pivot = new Vector2(0f, 0.5f);
        tagRect.sizeDelta = new Vector2(238f, 56f);
        tagRect.anchoredPosition = new Vector2(52f, 0f);

        SkewedPanel tag = tagRect.gameObject.AddComponent<SkewedPanel>();
        tag.Slant = 18f;
        tag.color = TagFace;
        tag.raycastTarget = false;

        RectTransform titleRect = CreateRect(tagRect, "Title");
        titleRect.anchorMin = Vector2.zero;
        titleRect.anchorMax = Vector2.one;
        titleRect.offsetMin = new Vector2(30f, 0f);
        titleRect.offsetMax = new Vector2(-20f, 0f);

        TMP_Text title = AddText(titleRect, "LOG", 30f, TextAlignmentOptions.MidlineLeft, FontStyles.Bold, TagInk, 10f);
        title.textWrappingMode = TextWrappingModes.NoWrap;

        RectTransform pageRect = CreateTextRect(
            window,
            "Pages",
            new Vector2(1f, 1f),
            new Vector2(1f, 1f),
            new Vector2(-48f, -40f),
            new Vector2(420f, 34f));

        pageLabel = AddText(pageRect, string.Empty, 20f, TextAlignmentOptions.TopRight, FontStyles.Bold, PageInk, 8f);
        pageLabel.textWrappingMode = TextWrappingModes.NoWrap;
    }

    private void BuildEntries()
    {
        bodyRect = CreateRect(window, "Entries");
        bodyRect.anchorMin = Vector2.zero;
        bodyRect.anchorMax = Vector2.one;
        bodyRect.offsetMin = new Vector2(56f, 100f);
        bodyRect.offsetMax = new Vector2(-56f, -150f);
        bodyHome = bodyRect.anchoredPosition;

        bodyLabel = AddText(bodyRect, string.Empty, 27f, TextAlignmentOptions.TopLeft, FontStyles.Normal, BodyInk, 0f);
        bodyLabel.lineSpacing = 8f;
        bodyLabel.richText = true;
        bodyLabel.overflowMode = TextOverflowModes.Truncate;
        bodyLabel.textWrappingMode = TextWrappingModes.Normal;
    }

    private void BuildScrollTrack()
    {
        RectTransform track = CreateRect(window, "ScrollTrack");
        track.anchorMin = new Vector2(1f, 1f);
        track.anchorMax = new Vector2(1f, 1f);
        track.pivot = new Vector2(1f, 1f);
        track.sizeDelta = new Vector2(3f, TrackHeight);
        track.anchoredPosition = new Vector2(-26f, -150f);

        Image trackImage = track.gameObject.AddComponent<Image>();
        trackImage.color = new Color(1f, 1f, 1f, 0.10f);
        trackImage.raycastTarget = false;

        thumb = CreateRect(track, "Thumb");
        thumb.anchorMin = new Vector2(0f, 1f);
        thumb.anchorMax = new Vector2(1f, 1f);
        thumb.pivot = new Vector2(0.5f, 1f);
        thumb.sizeDelta = new Vector2(0f, 80f);
        thumb.anchoredPosition = Vector2.zero;

        Image thumbImage = thumb.gameObject.AddComponent<Image>();
        thumbImage.color = new Color(1f, 1f, 1f, 0.62f);
        thumbImage.raycastTarget = false;

        thumbHeight = 80f;
    }

    private void BuildFooter()
    {
        RectTransform footerRect = CreateTextRect(
            window,
            "Footer",
            new Vector2(0f, 0f),
            new Vector2(0f, 0f),
            new Vector2(56f, 36f),
            new Vector2(980f, 30f));

        footerLabel = AddText(footerRect, string.Empty, 19f, TextAlignmentOptions.MidlineLeft, FontStyles.Bold, HintInk, 6f);
        footerLabel.fontStyle = FontStyles.Bold | FontStyles.UpperCase;
        footerLabel.textWrappingMode = TextWrappingModes.NoWrap;
    }

    private void BuildClosePlate()
    {
        RectTransform rect = CreateRect(window, "ClosePlate");
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(170f, 46f);
        rect.anchoredPosition = new Vector2(-48f, 24f);

        SkewedPanel edge = rect.gameObject.AddComponent<SkewedPanel>();
        edge.Slant = 14f;
        edge.color = new Color(0.92f, 0.92f, 0.93f, 0.9f);
        edge.raycastTarget = false;

        RectTransform faceRect = CreateRect(rect, "Face");
        faceRect.anchorMin = Vector2.zero;
        faceRect.anchorMax = Vector2.one;
        faceRect.offsetMin = new Vector2(3f, 3f);
        faceRect.offsetMax = new Vector2(-3f, -3f);

        Image face = faceRect.gameObject.AddComponent<Image>();
        face.color = TagFace;
        face.raycastTarget = true;

        Button button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = face;
        button.transition = Selectable.Transition.ColorTint;
        button.navigation = NoNavigation();

        ColorBlock colors = button.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(0.83f, 0.83f, 0.84f, 1f);
        colors.pressedColor = new Color(0.70f, 0.70f, 0.71f, 1f);
        colors.selectedColor = new Color(0.88f, 0.88f, 0.89f, 1f);
        colors.fadeDuration = 0.08f;
        button.colors = colors;

        button.onClick.AddListener(Close);

        RectTransform labelRect = CreateRect(rect, "Label");
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;

        TMP_Text label = AddText(labelRect, "CLOSE", 19f, TextAlignmentOptions.Center, FontStyles.Bold, TagInk, 6f);
        label.textWrappingMode = TextWrappingModes.NoWrap;
    }

    private static Navigation NoNavigation()
    {
        Navigation navigation = new Navigation();
        navigation.mode = Navigation.Mode.None;
        return navigation;
    }

    private static void CreateSlab(
        RectTransform parent,
        string name,
        Color color,
        Vector2 grow,
        Vector2 offset,
        float slant)
    {
        RectTransform rect = CreateRect(parent, name);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.offsetMin = new Vector2(-grow.x * 0.5f + offset.x, -grow.y * 0.5f + offset.y);
        rect.offsetMax = new Vector2(grow.x * 0.5f + offset.x, grow.y * 0.5f + offset.y);

        SkewedPanel slab = rect.gameObject.AddComponent<SkewedPanel>();
        slab.Slant = slant;
        slab.color = color;
        slab.raycastTarget = false;
    }

    private static RectTransform CreateRect(Transform parent, string name)
    {
        var child = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)child.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static RectTransform CreateTextRect(
        Transform parent,
        string name,
        Vector2 anchor,
        Vector2 pivot,
        Vector2 position,
        Vector2 size)
    {
        RectTransform rect = CreateRect(parent, name);
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.pivot = pivot;
        rect.sizeDelta = size;
        rect.anchoredPosition = position;
        return rect;
    }

    private TMP_Text AddText(
        RectTransform rect,
        string text,
        float size,
        TextAlignmentOptions alignment,
        FontStyles style,
        Color color,
        float spacing)
    {
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        label.font = logFont;
        label.text = text;
        label.fontSize = size;
        label.enableAutoSizing = false;
        label.alignment = alignment;
        label.fontStyle = style;
        label.characterSpacing = spacing;
        label.color = color;
        label.raycastTarget = false;
        return label;
    }
}
