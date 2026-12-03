using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// The dialogue box's quick menu, the row of actions every visual novel puts on its textbox:
/// LOG (open the backlog), AUTO (advance on its own at a reading pace) and FAST FORWARD (blaze
/// through the text with a wind effect, stopping at a choice). The plates are clickable, and each
/// one has a keyboard and pad shortcut, so the whole story can be driven without a mouse.
///
/// Auto and fast-forward work through the scene's own Next button, so they behave exactly like
/// the player pressing it, and the typewriter is finished early line by line so fast-forward
/// really does move.
/// </summary>
[DisallowMultipleComponent]
public sealed class DialogueTools : MonoBehaviour
{
    private const float AutoBaseDelay = 1.25f;
    private const float AutoPerCharacter = 0.014f;
    private const float AutoMaxDelay = 4.2f;

    // Fast-forward presses Next as fast as a frame allows on top of finishing the line instantly.
    private const float FastForwardInterval = 0.022f;
    private const float AdvanceLockTimeout = 1f;

    // Scenes hold between lines with their own waits and fades. Fast-forward runs the clock at
    // this rate so those waits pass with it, and lets go of the clock the moment it stops.
    private const float FastForwardClock = 3f;

    // Finishing a line early with the confirm button collapses the scene's own post-line beat for
    // a moment, so the advance plate appears at once instead of after the wait. It is a short
    // burst, and the scene's own activation of Next, a choice set or the timeout ends it. The
    // scene still switches Next on itself, so a quick press can never run past a choice.
    private const float AdvanceNudgeClock = 6f;
    private const float AdvanceNudgeTimeout = 0.6f;

    // The quick menu is docked above the card's top edge, not inside it, so the box itself stays
    // clear for the line and the speaker.
    // LOG and AUTO are short; FAST FORWARD needs the room to be spelled out.
    private static readonly float[] PlateWidths = { 128f, 136f, 196f };
    private const float PlateHeight = 36f;
    private const float PlateGap = 10f;
    private const float PlateRight = 40f;
    private const float PlateLift = 8f;

    // The row's states: a lit edge and a lifted face under the pointer, a white flash on press,
    // and an inverted press while the plate is on.
    private static readonly Color PlateFaceIdle = new Color(0.02f, 0.02f, 0.022f, 0.92f);
    private static readonly Color PlateFaceHover = new Color(0.125f, 0.125f, 0.13f, 0.97f);
    private static readonly Color PlateFacePressed = new Color(0.90f, 0.90f, 0.91f, 1f);
    private static readonly Color PlateFaceActive = new Color(0.94f, 0.94f, 0.95f, 1f);
    private static readonly Color PlateFaceActiveHover = new Color(0.82f, 0.82f, 0.83f, 1f);
    private static readonly Color PlateEdgeIdle = new Color(1f, 1f, 1f, 0.45f);
    private static readonly Color PlateEdgeHot = new Color(1f, 1f, 1f, 1f);
    private static readonly Color PlateInkLight = new Color(0.92f, 0.92f, 0.93f, 0.92f);
    private static readonly Color PlateInkDark = new Color(0.05f, 0.05f, 0.05f, 1f);

    private sealed class Plate
    {
        public string id;
        public RectTransform rect;
        public SkewedPanel edge;
        public SkewedPanel face;
        public TMP_Text label;
        public bool active;
        public bool hovering;
        public bool pressed;
    }

    private RectTransform card;
    private TMP_Text nameText;
    private TMP_Text bodyText;
    private Button nextButton;
    private List<Button> choices;

    private readonly List<Plate> plates = new List<Plate>();

    private DialogueLog log;
    private DialogueWind wind;
    private DialogueBoxUI box;

    private bool autoOn;
    private bool fastForwardToggled;
    private float autoTimer;
    private float fastForwardTimer;
    private float nextResolveAt;
    private bool fastForwardOwnsInstant;
    private bool fastForwardOwnsClock;
    private bool advanceLocked;
    private string armedBody;
    private float advanceLockedAt;

    private bool advanceNudging;
    private float advanceNudgeEndsAt;
    private string advanceNudgeBody;

    /// <summary>
    /// True while the short burst that follows an early finish is running the clock fast, so the
    /// pause menu records a normal clock instead of the burst's and never restores the game at it.
    /// </summary>
    public static bool HoldsAdvanceClock { get; private set; }

    private string lastBody;
    private string lastSpeaker;

    private bool labelsForPad;
    private bool labelsInitialised;

    public void Initialize(
        RectTransform cardRect,
        TMP_Text speakerText,
        TMP_Text lineText,
        Button next,
        List<Button> choiceButtons)
    {
        box = GetComponent<DialogueBoxUI>();

        card = cardRect;
        nameText = speakerText;
        bodyText = lineText;
        nextButton = next;
        choices = choiceButtons;

        lastBody = bodyText != null ? bodyText.text : string.Empty;
        lastSpeaker = nameText != null ? nameText.text : string.Empty;

        log = gameObject.AddComponent<DialogueLog>();
        log.Initialize(transform as RectTransform, bodyText != null ? bodyText.font : null);

        Canvas canvas = cardRect != null ? cardRect.GetComponentInParent<Canvas>() : null;
        if (canvas != null)
        {
            wind = gameObject.AddComponent<DialogueWind>();
            wind.Initialize(canvas.transform as RectTransform, cardRect);
        }

        BuildPlates();
    }

    private void Update()
    {
        if (bodyText == null)
        {
            return;
        }

        RecordLine();
        TickAdvanceNudge();

        // Pausing or opening the backlog puts auto and fast-forward away instead of letting them
        // run on underneath the screen the player is now reading.
        if ((SaveMenuUI.Instance != null && SaveMenuUI.Instance.IsOpen) || DialogueLog.IsOpen)
        {
            autoOn = false;
            fastForwardToggled = false;
            autoTimer = 0f;
            fastForwardTimer = 0f;
            EndAdvanceNudge();
            ReleaseInstant();

            if (box != null)
            {
                box.SetAdvanceVisualsHidden(false);
            }

            UpdatePlates();
            return;
        }

        // Fast-forward shows every line whole the moment it is handed over, instead of typing it
        // and then jumping to the end. This runs before the card check so a scene that switches
        // its box off between lines cannot leave a line typing at normal speed.
        if (FastForwardActive)
        {
            TextCreator.InstantMode = true;
            fastForwardOwnsInstant = true;

            if (TextCreator.IsTyping)
            {
                TextCreator.SkipToEnd();
            }
        }
        else
        {
            ReleaseInstant();
        }

        SetFastForwardClock(FastForwardActive);

        // Fast-forward drives the scene itself, so its advance plate and arrow stay out of the
        // way instead of flickering on and off between lines.
        if (box != null)
        {
            box.SetAdvanceVisualsHidden(FastForwardActive);
        }

        if (card == null || !card.gameObject.activeInHierarchy)
        {
            EndAdvanceNudge();
            UpdatePlates();
            return;
        }

        HandleShortcuts();

        if (AnyChoiceShowing())
        {
            autoOn = false;
            fastForwardToggled = false;
        }

        UnlockAdvance();
        TickAdvance();
        UpdatePlates();
    }

    /// <summary>
    /// Gives the typewriter back its normal pace when fast-forward stops. Only the mode this
    /// component turned on is cleared, so a save being replayed keeps its own instant mode.
    /// </summary>
    private void ReleaseInstant()
    {
        if (fastForwardOwnsInstant)
        {
            TextCreator.InstantMode = false;
            fastForwardOwnsInstant = false;

            // If fast-forward stopped between lines, the line on screen may have been left faded
            // out by a reveal that was cut short. Put it back at full strength before handing the
            // controls back, so stopping never leaves a blank box.
            TextCreator.EnsureVisible();
        }
    }

    /// <summary>
    /// Runs the scene clock faster while fast-forward is on, so the waits and fades between lines
    /// move with it. It only claims a clock that is sitting at normal speed, and only gives back
    /// one it still holds, so a pause (which sets the clock to zero) is never undone here.
    /// </summary>
    private void SetFastForwardClock(bool on)
    {
        if (on)
        {
            if (!fastForwardOwnsClock && Mathf.Abs(Time.timeScale - 1f) < 0.01f)
            {
                Time.timeScale = FastForwardClock;
                fastForwardOwnsClock = true;
            }

            return;
        }

        if (!fastForwardOwnsClock)
        {
            return;
        }

        fastForwardOwnsClock = false;

        if (Time.timeScale > 0.01f && Mathf.Abs(Time.timeScale - FastForwardClock) < 0.01f)
        {
            Time.timeScale = 1f;
        }
    }

    /// <summary>
    /// Finishing a line with the confirm button hurries the scene's own post-line beat along, so
    /// its advance plate (or its choice set) appears at once instead of after the wait.
    /// </summary>
    private void OnLineSkipped()
    {
        if (box == null)
        {
            return;
        }

        BeginAdvanceNudge();
    }

    /// <summary>
    /// Starts the short clock burst after an early finish. It only takes a clock sitting at normal
    /// speed, so a pause, fast-forward or a save replay keeps its own.
    /// </summary>
    private void BeginAdvanceNudge()
    {
        if (FastForwardActive || Mathf.Abs(Time.timeScale - 1f) > 0.01f)
        {
            return;
        }

        // The scene is already offering the next line, so there is nothing to hurry along.
        if (ResolveNextButton() != null)
        {
            return;
        }

        if (!advanceNudging)
        {
            Time.timeScale = AdvanceNudgeClock;
            advanceNudging = true;
            HoldsAdvanceClock = true;
        }

        advanceNudgeBody = bodyText != null ? bodyText.text : string.Empty;
        advanceNudgeEndsAt = Time.unscaledTime + AdvanceNudgeTimeout;
    }

    /// <summary>
    /// Watches the burst. It ends the moment the scene offers Next, raises a choice, hands over a
    /// new line, or the burst runs out, so it never keeps the world running fast.
    /// </summary>
    private void TickAdvanceNudge()
    {
        if (!advanceNudging)
        {
            return;
        }

        bool newLine = bodyText != null
            && !string.Equals(bodyText.text, advanceNudgeBody, System.StringComparison.Ordinal);

        if (FastForwardActive
            || Time.timeScale <= 0.01f
            || newLine
            || AnyChoiceShowing()
            || ResolveNextButton() != null
            || Time.unscaledTime >= advanceNudgeEndsAt)
        {
            EndAdvanceNudge();
        }
    }

    private void EndAdvanceNudge()
    {
        if (!advanceNudging)
        {
            return;
        }

        advanceNudging = false;
        HoldsAdvanceClock = false;
        advanceNudgeBody = null;

        // Give the clock back only if it is still the burst's: a pause or a replay has taken it.
        if (Mathf.Abs(Time.timeScale - AdvanceNudgeClock) < 0.01f)
        {
            Time.timeScale = 1f;
        }
    }

    private void OnEnable()
    {
        TextCreator.LineSkipped += OnLineSkipped;
    }

    private void OnDisable()
    {
        TextCreator.LineSkipped -= OnLineSkipped;

        EndAdvanceNudge();
        ReleaseInstant();
        SetFastForwardClock(false);

        if (box != null)
        {
            box.SetAdvanceVisualsHidden(false);
        }
    }

    // ---------------------------------------------------------------- recording

    /// <summary>
    /// Hands each new line to the backlog. The label holds the whole line the moment it is set,
    /// so a line is recorded once, not once per typed character.
    /// </summary>
    private void RecordLine()
    {
        string body = bodyText.text;

        if (!string.IsNullOrEmpty(body)
            && (!string.Equals(body, lastBody, System.StringComparison.Ordinal)
                || !string.Equals(nameText != null ? nameText.text : string.Empty, lastSpeaker, System.StringComparison.Ordinal)))
        {
            DialogueLog.Record(nameText != null ? nameText.text : string.Empty, body);
        }

        lastBody = body;
        lastSpeaker = nameText != null ? nameText.text : string.Empty;
    }

    // ---------------------------------------------------------------- auto and fast-forward

    private bool FastForwardActive
    {
        get { return fastForwardToggled || FastForwardHeld(); }
    }

    private void TickAdvance()
    {
        if (AnyChoiceShowing())
        {
            autoTimer = 0f;
            fastForwardTimer = 0f;
            return;
        }

        if (FastForwardActive)
        {
            autoTimer = 0f;

            if (TextCreator.IsTyping)
            {
                TextCreator.SkipToEnd();
                return;
            }

            if (!CanAdvance())
            {
                fastForwardTimer = 0f;
                return;
            }

            fastForwardTimer += Time.unscaledDeltaTime;

            if (fastForwardTimer >= FastForwardInterval)
            {
                fastForwardTimer = 0f;
                Advance();
            }

            return;
        }

        fastForwardTimer = 0f;

        if (!autoOn)
        {
            autoTimer = 0f;
            return;
        }

        if (TextCreator.IsTyping || !CanAdvance())
        {
            autoTimer = 0f;
            return;
        }

        autoTimer += Time.unscaledDeltaTime;

        if (autoTimer >= AutoDelay())
        {
            autoTimer = 0f;
            Advance();
        }
    }

    private float AutoDelay()
    {
        int characters = bodyText != null ? bodyText.text.Length : 0;
        return Mathf.Clamp(AutoBaseDelay + characters * AutoPerCharacter, AutoBaseDelay, AutoMaxDelay);
    }

    private bool CanAdvance()
    {
        return ResolveNextButton() != null;
    }

    /// <summary>
    /// The button that moves the scene on. It is normally the one handed in when the box was set
    /// up, but a scene can keep its Next button on another canvas, where that reference never
    /// reaches. In that case the button is looked up scene-wide, the same way the focus layer finds
    /// it, so auto and fast-forward are never left with nothing to press.
    /// </summary>
    private Button ResolveNextButton()
    {
        if (IsNextUsable(nextButton))
        {
            return nextButton;
        }

        if (Time.unscaledTime < nextResolveAt)
        {
            return null;
        }

        nextResolveAt = Time.unscaledTime + 0.2f;

        Button[] buttons = FindObjectsByType<Button>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];

            if (button == null || button.name.IndexOf("next", System.StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (button.name.IndexOf("sound", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                continue;
            }

            if (!IsNextUsable(button))
            {
                continue;
            }

            nextButton = button;
            return nextButton;
        }

        return null;
    }

    private static bool IsNextUsable(Button button)
    {
        return button != null
            && button.gameObject.activeInHierarchy
            && button.IsInteractable();
    }

    /// <summary>
    /// Presses the scene's Next button for the player. A short lock keeps a button that stays up
    /// for a frame from being pressed twice for the same line.
    /// </summary>
    private void Advance()
    {
        Button next = ResolveNextButton();

        if (next == null)
        {
            return;
        }

        advanceLocked = true;
        advanceLockedAt = Time.unscaledTime;
        armedBody = bodyText.text;

        next.onClick.Invoke();
    }

    private void UnlockAdvance()
    {
        if (!advanceLocked)
        {
            return;
        }

        bool timedOut = Time.unscaledTime - advanceLockedAt > AdvanceLockTimeout;
        bool lineChanged = !string.Equals(bodyText.text, armedBody, System.StringComparison.Ordinal);
        bool buttonGone = !IsNextUsable(nextButton);

        if (timedOut || lineChanged || buttonGone)
        {
            advanceLocked = false;
        }
    }

    private bool AnyChoiceShowing()
    {
        if (choices == null)
        {
            return false;
        }

        for (int i = 0; i < choices.Count; i++)
        {
            if (choices[i] != null && choices[i].gameObject.activeInHierarchy)
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- shortcuts

    private void HandleShortcuts()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        Gamepad gamepad = Gamepad.current;

        if (keyboard != null)
        {
            if (keyboard.tKey.wasPressedThisFrame)
            {
                ToggleAuto();
            }

            if (keyboard.sKey.wasPressedThisFrame || keyboard.fKey.wasPressedThisFrame)
            {
                ToggleFastForward();
            }
        }

        if (gamepad != null)
        {
            if (gamepad.buttonNorth.wasPressedThisFrame)
            {
                ToggleAuto();
            }

            if (gamepad.buttonWest.wasPressedThisFrame)
            {
                ToggleFastForward();
            }
        }
#endif
    }

    private static bool FastForwardHeld()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed))
        {
            return true;
        }

        Gamepad gamepad = Gamepad.current;
        return gamepad != null && gamepad.rightShoulder.isPressed;
#else
        return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
#endif
    }

    private void ToggleAuto()
    {
        autoOn = !autoOn;
        autoTimer = 0f;

        if (autoOn)
        {
            fastForwardToggled = false;
        }
    }

    private void ToggleFastForward()
    {
        fastForwardToggled = !fastForwardToggled;
        fastForwardTimer = 0f;

        if (fastForwardToggled)
        {
            autoOn = false;
        }
    }

    // ---------------------------------------------------------------- plates

    private void BuildPlates()
    {
        if (card == null)
        {
            return;
        }

        BuildDock();

        CreatePlate("LOG", "LOG", 0, DialogueLog.OpenLog);
        CreatePlate("AUTO", "AUTO", 1, ToggleAuto);
        CreatePlate("FAST", "FAST FORWARD", 2, ToggleFastForward);

        UpdatePlateLabels();
    }

    /// <summary>
    /// The one dark slab the three plates sit on, so over bright art the row still reads as a
    /// single piece of interface instead of three loose buttons.
    /// </summary>
    private void BuildDock()
    {
        Transform existing = card.Find("DialogueFX_ToolDock");
        RectTransform rect = existing as RectTransform;

        if (rect == null)
        {
            var child = new GameObject("DialogueFX_ToolDock", typeof(RectTransform));
            rect = (RectTransform)child.transform;
            rect.SetParent(card, false);
        }

        rect.anchorMin = new Vector2(1f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(
            PlateWidths[0] + PlateWidths[1] + PlateWidths[2] + 2f * PlateGap + 22f,
            PlateHeight + 20f);
        rect.anchoredPosition = new Vector2(-(PlateRight - 11f), PlateLift - 10f);
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;

        SkewedPanel edge = rect.GetComponent<SkewedPanel>();
        if (edge == null)
        {
            edge = rect.gameObject.AddComponent<SkewedPanel>();
        }

        edge.Slant = 14f;
        edge.color = new Color(1f, 1f, 1f, 0.20f);
        edge.raycastTarget = false;

        Transform faceExisting = rect.Find("Face");
        RectTransform faceRect = faceExisting as RectTransform;
        if (faceRect == null)
        {
            var faceObject = new GameObject("Face", typeof(RectTransform));
            faceRect = (RectTransform)faceObject.transform;
            faceRect.SetParent(rect, false);
        }

        faceRect.anchorMin = Vector2.zero;
        faceRect.anchorMax = Vector2.one;
        faceRect.offsetMin = new Vector2(1.5f, 1.5f);
        faceRect.offsetMax = new Vector2(-1.5f, -1.5f);

        SkewedPanel face = faceRect.GetComponent<SkewedPanel>();
        if (face == null)
        {
            face = faceRect.gameObject.AddComponent<SkewedPanel>();
        }

        face.Slant = 14f;
        face.color = new Color(0.008f, 0.008f, 0.009f, 0.88f);
        face.raycastTarget = false;
    }

    private void CreatePlate(string id, string label, int index, UnityEngine.Events.UnityAction action)
    {
        string objectName = "DialogueFX_Tool_" + id;
        Transform existing = card.Find(objectName);

        RectTransform rect;
        if (existing != null)
        {
            rect = existing as RectTransform;
        }
        else
        {
            var child = new GameObject(objectName, typeof(RectTransform));
            rect = (RectTransform)child.transform;
            rect.SetParent(card, false);
        }

        if (rect == null)
        {
            return;
        }

        rect.anchorMin = new Vector2(1f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(1f, 0f);
        float width = PlateWidths[Mathf.Clamp(index, 0, PlateWidths.Length - 1)];

        rect.sizeDelta = new Vector2(width, PlateHeight);

        float x = PlateRight;
        for (int i = 0; i < index && i < PlateWidths.Length; i++)
        {
            x += PlateWidths[i] + PlateGap;
        }

        rect.anchoredPosition = new Vector2(-x, PlateLift);
        rect.localScale = Vector3.one;
        rect.localRotation = Quaternion.identity;

        SkewedPanel edge = rect.GetComponent<SkewedPanel>();
        if (edge == null)
        {
            edge = rect.gameObject.AddComponent<SkewedPanel>();
        }

        edge.Slant = 14f;
        edge.color = new Color(1f, 1f, 1f, 0.45f);
        edge.raycastTarget = false;

        RectTransform faceRect = rect.Find("Face") as RectTransform;
        if (faceRect == null)
        {
            var faceObject = new GameObject("Face", typeof(RectTransform));
            faceRect = (RectTransform)faceObject.transform;
            faceRect.SetParent(rect, false);
        }

        faceRect.anchorMin = Vector2.zero;
        faceRect.anchorMax = Vector2.one;
        faceRect.offsetMin = new Vector2(2f, 2f);
        faceRect.offsetMax = new Vector2(-2f, -2f);

        SkewedPanel face = faceRect.GetComponent<SkewedPanel>();
        if (face == null)
        {
            face = faceRect.gameObject.AddComponent<SkewedPanel>();
        }

        face.Slant = 14f;
        face.color = new Color(0.02f, 0.02f, 0.022f, 0.92f);
        face.raycastTarget = true;

        Button button = rect.GetComponent<Button>();
        if (button == null)
        {
            button = rect.gameObject.AddComponent<Button>();
        }

        button.targetGraphic = face;
        button.transition = Selectable.Transition.None;

        Navigation navigation = new Navigation();
        navigation.mode = Navigation.Mode.None;
        button.navigation = navigation;

        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(() =>
        {
            // Clicking a quick-menu plate must not leave it holding the focus, or the next
            // Enter would toggle the menu again instead of advancing the line.
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }

            action();
        });

        RectTransform labelRect = faceRect.Find("Label") as RectTransform;
        if (labelRect == null)
        {
            var labelObject = new GameObject("Label", typeof(RectTransform));
            labelRect = (RectTransform)labelObject.transform;
            labelRect.SetParent(faceRect, false);
        }

        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = Vector2.zero;
        labelRect.offsetMax = Vector2.zero;

        TMP_Text text = labelRect.GetComponent<TMP_Text>();
        if (text == null)
        {
            text = labelRect.gameObject.AddComponent<TextMeshProUGUI>();
        }

        text.font = bodyText != null ? bodyText.font : null;
        text.text = label;
        text.fontSize = 15f;
        text.enableAutoSizing = false;
        text.fontStyle = FontStyles.Bold | FontStyles.UpperCase;
        text.alignment = TextAlignmentOptions.Center;
        text.characterSpacing = 3f;
        text.lineSpacing = 0f;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.color = new Color(0.92f, 0.92f, 0.93f, 0.92f);
        text.raycastTarget = false;

        plates.Add(new Plate
        {
            id = id,
            rect = rect,
            edge = edge,
            face = face,
            label = text,
            active = false,
        });

        DialogueToolPlateFx fx = rect.GetComponent<DialogueToolPlateFx>();
        if (fx == null)
        {
            fx = rect.gameObject.AddComponent<DialogueToolPlateFx>();
        }

        fx.owner = this;
        fx.id = id;
    }

    private void UpdatePlates()
    {
        UpdatePlateLabels();

        SetPlateActive(FindPlate("AUTO"), autoOn);
        SetPlateActive(FindPlate("FAST"), FastForwardActive);

        AnimatePlates();

        if (wind != null)
        {
            bool suspended = (SaveMenuUI.Instance != null && SaveMenuUI.Instance.IsOpen)
                || DialogueLog.IsOpen;

            wind.SetActive(!suspended && FastForwardActive && !AnyChoiceShowing());
        }
    }

    /// <summary>
    /// Eases each plate towards its hover, press or on state, so the row answers the pointer
    /// instead of blinking. It runs on unscaled time, like every other menu here.
    /// </summary>
    private void AnimatePlates()
    {
        float delta = Time.unscaledDeltaTime;

        if (delta <= 0f)
        {
            return;
        }

        float colorBlend = 1f - Mathf.Exp(-delta / 0.055f);
        float scaleBlend = 1f - Mathf.Exp(-delta / 0.05f);

        for (int i = 0; i < plates.Count; i++)
        {
            Plate plate = plates[i];

            if (plate.rect == null || plate.face == null || plate.edge == null || plate.label == null)
            {
                continue;
            }

            Color face;
            Color edge;
            Color ink;

            if (plate.active)
            {
                face = plate.pressed
                    ? PlateFaceIdle
                    : plate.hovering ? PlateFaceActiveHover : PlateFaceActive;

                edge = PlateEdgeHot;
                ink = plate.pressed ? PlateInkLight : PlateInkDark;
            }
            else
            {
                face = plate.pressed
                    ? PlateFacePressed
                    : plate.hovering ? PlateFaceHover : PlateFaceIdle;

                edge = plate.hovering || plate.pressed ? PlateEdgeHot : PlateEdgeIdle;
                ink = plate.pressed ? PlateInkDark : PlateInkLight;
            }

            plate.face.color = Color.Lerp(plate.face.color, face, colorBlend);
            plate.edge.color = Color.Lerp(plate.edge.color, edge, colorBlend);
            plate.label.color = Color.Lerp(plate.label.color, ink, colorBlend);

            float scale = plate.pressed ? 0.965f : plate.hovering ? 1.025f : 1f;
            plate.rect.localScale = Vector3.Lerp(plate.rect.localScale, Vector3.one * scale, scaleBlend);
        }
    }

    internal void SetPlateHover(string id, bool hovering)
    {
        Plate plate = FindPlate(id);

        if (plate != null)
        {
            plate.hovering = hovering;
        }
    }

    internal void SetPlatePress(string id, bool pressed)
    {
        Plate plate = FindPlate(id);

        if (plate != null)
        {
            plate.pressed = pressed;
        }
    }

    /// <summary>
    /// Each plate names the button that fires it on the device the player is actually holding, so
    /// the shortcuts do not need a second line inside the card.
    /// </summary>
    private void UpdatePlateLabels()
    {
        bool gamepad = InputNavigation.GamepadInUse;

        if (labelsInitialised && labelsForPad == gamepad)
        {
            return;
        }

        labelsInitialised = true;
        labelsForPad = gamepad;

        SetPlateLabel("LOG", gamepad ? "LOG  VIEW" : "LOG  TAB");
        SetPlateLabel("AUTO", gamepad ? "AUTO  Y" : "AUTO  T");
        SetPlateLabel("FAST", gamepad ? "FAST FORWARD  RB" : "FAST FORWARD  F");
    }

    private void SetPlateLabel(string id, string text)
    {
        Plate plate = FindPlate(id);
        if (plate != null && plate.label != null)
        {
            plate.label.text = text;
        }
    }

    private Plate FindPlate(string id)
    {
        for (int i = 0; i < plates.Count; i++)
        {
            if (plates[i].id == id)
            {
                return plates[i];
            }
        }

        return null;
    }

    private static void SetPlateActive(Plate plate, bool active)
    {
        if (plate == null)
        {
            return;
        }

        // The lit plate inverts to a white slab with black type; the colour itself is eased in
        // AnimatePlates so toggling auto or fast-forward is a state change, not a blink.
        plate.active = active;
    }
}

/// <summary>
/// Passes the pointer's hover and press states back to the quick-menu plate it belongs to.
/// </summary>
internal sealed class DialogueToolPlateFx : MonoBehaviour,
    IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
    public DialogueTools owner;
    public string id;

    public void OnPointerEnter(PointerEventData eventData)
    {
        SetHover(true);
        SaveMenuUI.PlayHoverCue();
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        SetHover(false);
        SetPress(false);
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        SetPress(true);
        SaveMenuUI.PlayClickCue();
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        SetPress(false);
    }

    private void OnDisable()
    {
        SetHover(false);
        SetPress(false);
    }

    private void SetHover(bool value)
    {
        if (owner != null)
        {
            owner.SetPlateHover(id, value);
        }
    }

    private void SetPress(bool value)
    {
        if (owner != null)
        {
            owner.SetPlatePress(id, value);
        }
    }
}
