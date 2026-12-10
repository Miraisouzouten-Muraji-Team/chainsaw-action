using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

public class OptionsMenuController : MonoBehaviour
{
    [SerializeField] private GameObject menuVisualRoot;
    [SerializeField] private GameObject firstSelected;

    [Header("Title Scene")]
    [SerializeField] private CanvasGroup titleControls;
    [SerializeField] private Button titleSettingsButton;
    [SerializeField] private InputSystemUIInputModule titleInputModule;

    private bool openedFromTitle;
    private bool titleWasInteractable;
    private bool titleBlockedRaycasts;
    private bool deselectedOnBackgroundClick;

    private void Awake()
    {
        if (menuVisualRoot != null)
        {
            menuVisualRoot.SetActive(false);
        }
    }

    private void Update()
    {
        if (!openedFromTitle)
            return;

        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
            Gamepad.current?.buttonEast.wasPressedThisFrame == true ||
            (titleInputModule != null && titleInputModule.cancel?.action?.WasPressedThisFrame() == true))
        {
            CloseFromTitle();
        }
    }

    public void OpenFromTitle()
    {
        if (!isActiveAndEnabled || openedFromTitle || titleControls == null || menuVisualRoot == null)
            return;

        openedFromTitle = true;
        titleWasInteractable = titleControls.interactable;
        titleBlockedRaycasts = titleControls.blocksRaycasts;
        titleControls.interactable = false;
        titleControls.blocksRaycasts = false;

        if (titleInputModule != null)
        {
            deselectedOnBackgroundClick = titleInputModule.deselectOnBackgroundClick;
            titleInputModule.deselectOnBackgroundClick = false;
        }

        OpenFromPause();
    }

    public void CloseFromTitle()
    {
        if (!openedFromTitle)
            return;

        openedFromTitle = false;
        CloseFromPause();

        if (titleControls != null)
        {
            titleControls.interactable = titleWasInteractable;
            titleControls.blocksRaycasts = titleBlockedRaycasts;
        }

        if (titleInputModule != null)
        {
            titleInputModule.deselectOnBackgroundClick = deselectedOnBackgroundClick;
        }

        if (titleSettingsButton != null && titleSettingsButton.isActiveAndEnabled && EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(titleSettingsButton.gameObject);
        }
    }

    public void OpenFromPause()
    {
        if (menuVisualRoot == null)
            return;

        menuVisualRoot.SetActive(true);
        if (EventSystem.current != null && firstSelected != null)
        {
            EventSystem.current.SetSelectedGameObject(firstSelected);
        }
    }

    public void CloseFromPause()
    {
        SettingsManager.Instance?.Save();
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }

        if (menuVisualRoot != null)
        {
            menuVisualRoot.SetActive(false);
        }
    }

    private void OnDisable()
    {
        CloseFromTitle();
    }
}
