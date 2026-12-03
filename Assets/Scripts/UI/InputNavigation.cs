using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
#endif
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Makes the game playable without a mouse, and without a keyboard when a pad is connected.
///
/// The menus already accept the arrow keys, the pad's stick and d-pad, and Enter/A through the
/// EventSystem, but the dialogue scenes only ever show and hide their Next and choice buttons:
/// nothing is focused by default, and a button that is switched off and on again loses the focus,
/// which leaves the pad with nothing to press. This component therefore keeps a valid focus at
/// all times, preferring the controls that matter (a choice set, then Next), and it lets the
/// confirm button finish the typewriter early the way a visual novel does.
///
/// It also remembers whether the player is holding a pad or a keyboard, so the dialogue box can
/// print the controls they are actually using.
/// </summary>
[DisallowMultipleComponent]
public sealed class InputNavigation : MonoBehaviour
{
    /// <summary>How often a scene is searched for a new control to focus. Cheap and invisible.</summary>
    private const float RescanInterval = 0.12f;

    /// <summary>
    /// Safety net for a title screen whose "press any key" prompt never grants focus (for example
    /// because its selection bar was left unwired). After this long the layer takes over.
    /// </summary>
    private const float TitleFocusTimeout = 6f;

    /// <summary>How long a freshly raised choice set ignores the confirm button.</summary>
    private const float ChoiceGrace = 0.4f;

    /// <summary>
    /// How long the confirm button must be still before a choice accepts it. A player hammering
    /// Enter to skip a line keeps resetting this, so those presses can never pick an answer.
    /// </summary>
    private const float ChoiceQuietTime = 0.35f;

    private static InputNavigation instance;

    private float nextScan;
    private float titleFocusDeadline;
    private bool gamepadInUse;
    private bool cursorHidden;

    private bool choicesWereShowing;
    private float choicesShownAt;
    private float lastConfirmAt = float.NegativeInfinity;

    /// <summary>
    /// True while the player is driving the game with a pad, so on-screen prompts can name the
    /// pad's buttons instead of the keyboard's.
    /// </summary>
    public static bool GamepadInUse
    {
        get { return instance != null && instance.gamepadInUse; }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        if (instance != null)
        {
            return;
        }

        var host = new GameObject("InputNavigation");
        DontDestroyOnLoad(host);
        host.AddComponent<InputNavigation>();
    }

    private void Awake()
    {
        if (instance != null && instance != this)
        {
            Destroy(gameObject);
            return;
        }

        instance = this;
        cursorHidden = !Cursor.visible;
        SceneManager.sceneLoaded += OnSceneLoaded;

        // The first scene was already loaded before this component existed, so its scene-loaded
        // hook never ran for it.
        OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    private void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        UnlockChoiceInput();

        if (instance == this)
        {
            // Never leave the pointer hidden behind once this layer is gone.
            Cursor.visible = true;
            cursorHidden = false;
            instance = null;
        }
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        UnlockChoiceInput();
        choicesWereShowing = false;
        nextScan = 0f;

        // The title screen hands focus to its first label itself once "press any key" has been
        // answered. Nothing may be selected before that, or the same key press that answers the
        // prompt would also press a menu button.
        titleFocusDeadline = Object.FindFirstObjectByType<PressAnyKeyPrompt>() != null
            ? Time.unscaledTime + TitleFocusTimeout
            : 0f;
    }

    private void Update()
    {
        TrackLastDevice();

        // Pause, save and log screens own the input while they are up.
        bool menuOpen = SaveMenuUI.Instance != null && SaveMenuUI.Instance.IsOpen;
        bool logOpen = DialogueLog.IsOpen;

        bool confirm = !menuOpen && !logOpen && ConfirmPressedThisFrame();

        if (confirm)
        {
            lastConfirmAt = Time.unscaledTime;
        }

        if (confirm && TextCreator.IsTyping)
        {
            TextCreator.SkipToEnd();
        }

        if (menuOpen || logOpen)
        {
            UnlockChoiceInput();
            return;
        }

        GuardChoiceInput();
        KeepFocus();
    }

    // ---------------------------------------------------------------- choices

    /// <summary>
    /// Keeps the presses used to skip a line from rolling on into an answer. A choice set that
    /// has just appeared waits a short beat, and while the confirm button is still being
    /// hammered it waits some more, so a player spamming Enter can never pick a choice by
    /// accident. Reading for a moment and pressing once works normally.
    /// </summary>
    private void GuardChoiceInput()
    {
        bool showing = DialogueBoxUI.ChoicesShowingNow;

        if (showing && !choicesWereShowing)
        {
            choicesShownAt = Time.unscaledTime;
        }

        choicesWereShowing = showing;

        if (!showing)
        {
            UnlockChoiceInput();
            return;
        }

        float now = Time.unscaledTime;
        bool locked = now - choicesShownAt < ChoiceGrace
            || now - lastConfirmAt < ChoiceQuietTime;

        if (locked)
        {
            LockChoiceInput();
        }
        else
        {
            UnlockChoiceInput();
        }
    }

    private void LockChoiceInput()
    {
        SetSubmitSuppressed(true);
    }

    private void UnlockChoiceInput()
    {
        SetSubmitSuppressed(false);
    }

    /// <summary>
    /// Stops the confirm button from submitting for a moment without touching the plates, so a
    /// player spamming Enter cannot pick an answer while the stick and d-pad still move the
    /// selection normally. Only the UI module's submit action is switched off, and only one this
    /// layer switched off is ever switched back on.
    /// </summary>
    private void SetSubmitSuppressed(bool suppress)
    {
#if ENABLE_INPUT_SYSTEM
        if (suppress)
        {
            if (suppressedSubmit != null)
            {
                return;
            }

            EventSystem system = EventSystem.current;
            InputSystemUIInputModule module = system != null
                ? system.currentInputModule as InputSystemUIInputModule
                : null;

            InputAction action = module != null && module.submit != null
                ? module.submit.action
                : null;

            if (action == null || !action.enabled)
            {
                return;
            }

            action.Disable();
            suppressedSubmit = action;
            return;
        }

        if (suppressedSubmit == null)
        {
            return;
        }

        try
        {
            if (!suppressedSubmit.enabled)
            {
                suppressedSubmit.Enable();
            }
        }
        catch (System.Exception)
        {
            // The module that owned the action has been torn down with its scene; there is
            // nothing left to give back.
        }

        suppressedSubmit = null;
#endif
    }

    // ---------------------------------------------------------------- focus

    /// <summary>
    /// Keeps one control focused, so the pad and the keyboard always have something to move on
    /// and press. Focus only moves by itself when it is lost or when a choice set arrives.
    /// </summary>
    private void KeepFocus()
    {
        EventSystem system = EventSystem.current;
        if (system == null)
        {
            return;
        }

        if (Time.unscaledTime < titleFocusDeadline)
        {
            if (system.currentSelectedGameObject == null)
            {
                return;
            }

            titleFocusDeadline = 0f;
        }

        if (Time.unscaledTime < nextScan)
        {
            return;
        }

        nextScan = Time.unscaledTime + RescanInterval;

        Selectable selected = CurrentSelection(system);

        // A quick-menu plate or the corner pause tab must never keep the focus: the submit action
        // that Enter and the pad's south button send would activate it instead of the line, so
        // Enter could advance the story and open the pause menu with the same press.
        if (selected != null && IsDialogueChrome(selected))
        {
            system.SetSelectedGameObject(null);
            selected = null;
        }

        if (selected != null && IsUsable(selected))
        {
            // The focus stays put unless a choice set has just been raised over the line. Anything
            // else the player deliberately moved to (the box's quick-menu plates included) is left
            // alone.
            Button better = FindBest();
            if (better != null && Priority(better) == 0 && Priority(selected) != 0)
            {
                system.SetSelectedGameObject(better.gameObject);
            }

            return;
        }

        Button best = FindBest();
        if (best != null)
        {
            system.SetSelectedGameObject(best.gameObject);
        }
    }

    private static Selectable CurrentSelection(EventSystem system)
    {
        GameObject current = system.currentSelectedGameObject;
        return current != null ? current.GetComponent<Selectable>() : null;
    }

    /// <summary>
    /// The control a player most wants next: a choice, then the button that advances the line,
    /// then anything else in reading order (top to bottom, left to right).
    /// </summary>
    private static Button FindBest()
    {
        Button[] buttons = Object.FindObjectsByType<Button>(
            FindObjectsInactive.Exclude,
            FindObjectsSortMode.None);

        Button best = null;
        int bestPriority = int.MaxValue;
        Vector2 bestPosition = Vector2.zero;

        for (int i = 0; i < buttons.Length; i++)
        {
            Button button = buttons[i];
            if (!IsUsable(button))
            {
                continue;
            }

            // The quick-menu plates and the corner pause tab are clicked or reached with their
            // shortcuts; they are never the thing an idle focus is put on, or the confirm button
            // would toggle a menu (or pause the game) instead of advancing the line.
            if (IsDialogueChrome(button))
            {
                continue;
            }

            int priority = Priority(button);
            Vector2 position = button.transform.position;

            bool higher = priority < bestPriority;
            bool sameRowToTheLeft = priority == bestPriority
                && Mathf.Abs(position.y - bestPosition.y) <= 0.5f
                && position.x < bestPosition.x;
            bool above = priority == bestPriority && position.y > bestPosition.y + 0.5f;

            if (best == null || higher || above || sameRowToTheLeft)
            {
                best = button;
                bestPriority = priority;
                bestPosition = position;
            }
        }

        return best;
    }

    /// <summary>
    /// Controls that belong to the dialogue presentation rather than to the line: the quick menu
    /// above the card and the corner pause tab. They are pointer targets and shortcuts only.
    /// </summary>
    private static bool IsDialogueChrome(Selectable selectable)
    {
        string name = selectable.gameObject.name;

        return name.StartsWith("DialogueFX_Tool", System.StringComparison.Ordinal)
            || name == "PauseButton";
    }

    private static int Priority(Selectable selectable)
    {
        if (selectable == null)
        {
            return 3;
        }

        string objectName = selectable.gameObject.name.ToLowerInvariant();

        if (objectName.Contains("choice"))
        {
            return 0;
        }

        if (objectName.Contains("next") || objectName.Contains("continue") || objectName.Contains("advance"))
        {
            return 1;
        }

        return 2;
    }

    /// <summary>
    /// A control is a target only when it is really on screen: switched on, interactable, and not
    /// inside a faded-out group or a canvas the menu has switched off without deactivating.
    /// </summary>
    private static bool IsUsable(Selectable selectable)
    {
        if (selectable == null || !selectable.gameObject.activeInHierarchy)
        {
            return false;
        }

        if (!selectable.IsActive() || !selectable.IsInteractable())
        {
            return false;
        }

        return IsVisible(selectable.transform);
    }

    private static bool IsVisible(Transform target)
    {
        for (Transform current = target; current != null; current = current.parent)
        {
            Canvas canvas = current.GetComponent<Canvas>();
            if (canvas != null && !canvas.enabled)
            {
                return false;
            }

            CanvasGroup group = current.GetComponent<CanvasGroup>();
            if (group != null && (group.alpha < 0.5f || !group.interactable || !group.blocksRaycasts))
            {
                return false;
            }
        }

        return true;
    }

    // ---------------------------------------------------------------- input

    /// <summary>True on the frame Enter, Space or the pad's south button goes down.</summary>
    private static bool ConfirmPressedThisFrame()
    {
#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null
            && (keyboard.enterKey.wasPressedThisFrame
                || keyboard.numpadEnterKey.wasPressedThisFrame
                || keyboard.spaceKey.wasPressedThisFrame))
        {
            return true;
        }

        Gamepad gamepad = Gamepad.current;
        return gamepad != null && gamepad.buttonSouth.wasPressedThisFrame;
#else
        return Input.GetKeyDown(KeyCode.Return)
            || Input.GetKeyDown(KeyCode.KeypadEnter)
            || Input.GetKeyDown(KeyCode.Space)
            || Input.GetKeyDown(KeyCode.JoystickButton0);
#endif
    }

    /// <summary>
    /// Remembers the device that just acted, so prompts can name its buttons, and keeps the mouse
    /// pointer out of the way while a pad is in use. Any real mouse movement or click brings it
    /// back, so a player can switch to the pointer at any time.
    /// </summary>
    private void TrackLastDevice()
    {
#if ENABLE_INPUT_SYSTEM
        // The mouse is checked first: if it moved in the same frame as a pad press, the player is
        // reaching for the pointer, so the pointer wins and stays visible.
        Mouse mouse = Mouse.current;
        bool mouseUsed = mouse != null
            && (mouse.delta.ReadValue().sqrMagnitude > 1f
                || mouse.scroll.ReadValue().sqrMagnitude > 0f
                || mouse.leftButton.wasPressedThisFrame
                || mouse.rightButton.wasPressedThisFrame
                || mouse.middleButton.wasPressedThisFrame);

        if (mouseUsed)
        {
            gamepadInUse = false;
            SetCursorHidden(false);
            return;
        }

        Gamepad gamepad = Gamepad.current;
        if (gamepad != null && GamepadWasUsed(gamepad))
        {
            gamepadInUse = true;
            SetCursorHidden(true);
            return;
        }

        // A keyboard does not need the pointer either, but it must not hide one the player is
        // already using; it only takes the prompts back from the pad.
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.anyKey.wasPressedThisFrame)
        {
            gamepadInUse = false;
        }
#endif
    }

    private void SetCursorHidden(bool hidden)
    {
        if (cursorHidden == hidden)
        {
            return;
        }

        cursorHidden = hidden;
        Cursor.visible = !hidden;
    }

#if ENABLE_INPUT_SYSTEM
    private InputAction suppressedSubmit;

    private static bool GamepadWasUsed(Gamepad gamepad)
    {
        if (gamepad.leftStick.ReadValue().sqrMagnitude > 0.09f
            || gamepad.rightStick.ReadValue().sqrMagnitude > 0.09f
            || gamepad.dpad.ReadValue().sqrMagnitude > 0.25f)
        {
            return true;
        }

        return gamepad.buttonSouth.wasPressedThisFrame
            || gamepad.buttonEast.wasPressedThisFrame
            || gamepad.buttonWest.wasPressedThisFrame
            || gamepad.buttonNorth.wasPressedThisFrame
            || gamepad.startButton.wasPressedThisFrame
            || gamepad.selectButton.wasPressedThisFrame
            || gamepad.leftShoulder.wasPressedThisFrame
            || gamepad.rightShoulder.wasPressedThisFrame
            || gamepad.leftTrigger.wasPressedThisFrame
            || gamepad.rightTrigger.wasPressedThisFrame;
    }
#endif
}
