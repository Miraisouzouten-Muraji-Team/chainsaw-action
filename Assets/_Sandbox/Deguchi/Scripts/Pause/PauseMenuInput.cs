using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

[DefaultExecutionOrder(-100)]
public class PauseMenuInput : MonoBehaviour
{
    [SerializeField] private PauseMenuController pauseMenu;

    private InputActionAsset actions;
    private InputAction toggle;
    private InputAction back;
    private InputActionReference move;
    private InputActionReference submit;
    private InputSystemUIInputModule activeModule;
    private ModuleActions previousActions;
    private GameObject previousSelection;

    private void Awake()
    {
        actions = ScriptableObject.CreateInstance<InputActionAsset>();
        InputActionMap map = actions.AddActionMap("PauseMenu");

        toggle = map.AddAction("Toggle", InputActionType.Button, "<Gamepad>/start");
        back = map.AddAction("Back", InputActionType.Button, "<Gamepad>/buttonEast");

        InputAction navigate = map.AddAction("Navigate", InputActionType.Value,
            "<Gamepad>/leftStick", expectedControlLayout: "Vector2");
        navigate.AddBinding("<Gamepad>/dpad");
        navigate.AddBinding("<Gamepad>/rightStick");
        InputAction confirm = map.AddAction("Submit", InputActionType.Button, "<Gamepad>/buttonSouth");

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        toggle.AddBinding("<Keyboard>/p");
        back.AddBinding("<Keyboard>/backspace");
        navigate.AddCompositeBinding("2DVector")
            .With("Up", "<Keyboard>/upArrow")
            .With("Down", "<Keyboard>/downArrow")
            .With("Left", "<Keyboard>/leftArrow")
            .With("Right", "<Keyboard>/rightArrow");
        confirm.AddBinding("<Keyboard>/enter");
#endif

        move = InputActionReference.Create(navigate);
        submit = InputActionReference.Create(confirm);
    }

    private void OnEnable()
    {
        toggle.Enable();
    }

    private void Update()
    {
        if (pauseMenu == null)
            return;

        if (toggle.WasPressedThisFrame())
            pauseMenu.HandleMenuButton();
        else if (pauseMenu.IsPaused && back.WasPressedThisFrame())
            pauseMenu.HandleBackButton();
    }

    internal bool BeginNavigation()
    {
        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null)
        {
            var holder = new GameObject("Pause Menu EventSystem");
            holder.transform.SetParent(transform, false);
            eventSystem = holder.AddComponent<EventSystem>();
            holder.AddComponent<InputSystemUIInputModule>();
        }

        var module = eventSystem.currentInputModule as InputSystemUIInputModule
            ?? eventSystem.GetComponent<InputSystemUIInputModule>();
        if (module == null || !module.isActiveAndEnabled)
            return false;

        // ポーズ中だけ、このモジュールの入力参照を差し替える。
        activeModule = module;
        previousSelection = eventSystem.currentSelectedGameObject;
        previousActions = new ModuleActions(module);
        new ModuleActions(move, submit).Apply(module);
        back.Enable();
        return true;
    }

    internal void EndNavigation()
    {
        back.Disable();
        if (activeModule != null)
        {
            previousActions.Apply(activeModule);
            EventSystem eventSystem = EventSystem.current;
            if (eventSystem != null && eventSystem.gameObject == activeModule.gameObject &&
                previousSelection != null && previousSelection.activeInHierarchy)
            {
                eventSystem.SetSelectedGameObject(previousSelection);
            }
        }

        activeModule = null;
        previousActions = default;
        previousSelection = null;
    }

    private void OnDisable()
    {
        toggle.Disable();
        if (pauseMenu != null && pauseMenu.isActiveAndEnabled)
            pauseMenu.ClosePauseMenu();

        EndNavigation();
    }

    private void OnDestroy()
    {
        Destroy(move);
        Destroy(submit);
        Destroy(actions);
    }

    private readonly struct ModuleActions
    {
        private readonly InputActionReference point;
        private readonly InputActionReference leftClick;
        private readonly InputActionReference middleClick;
        private readonly InputActionReference rightClick;
        private readonly InputActionReference scrollWheel;
        private readonly InputActionReference trackedPosition;
        private readonly InputActionReference trackedOrientation;
        private readonly InputActionReference move;
        private readonly InputActionReference submit;
        private readonly InputActionReference cancel;
        private readonly bool deselectOnBackgroundClick;

        public ModuleActions(InputSystemUIInputModule module)
        {
            point = module.point;
            leftClick = module.leftClick;
            middleClick = module.middleClick;
            rightClick = module.rightClick;
            scrollWheel = module.scrollWheel;
            trackedPosition = module.trackedDevicePosition;
            trackedOrientation = module.trackedDeviceOrientation;
            move = module.move;
            submit = module.submit;
            cancel = module.cancel;
            deselectOnBackgroundClick = module.deselectOnBackgroundClick;
        }

        public ModuleActions(InputActionReference move, InputActionReference submit) : this()
        {
            this.move = move;
            this.submit = submit;
        }

        public void Apply(InputSystemUIInputModule module)
        {
            module.deselectOnBackgroundClick = deselectOnBackgroundClick;
            module.point = point;
            module.leftClick = leftClick;
            module.middleClick = middleClick;
            module.rightClick = rightClick;
            module.scrollWheel = scrollWheel;
            module.trackedDevicePosition = trackedPosition;
            module.trackedDeviceOrientation = trackedOrientation;
            module.move = move;
            module.submit = submit;
            module.cancel = cancel;
        }
    }
}
