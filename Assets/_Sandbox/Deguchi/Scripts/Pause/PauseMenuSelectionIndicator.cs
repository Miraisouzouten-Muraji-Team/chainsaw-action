using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class PauseMenuSelectionIndicator :
    MonoBehaviour,
    ISelectHandler,
    IDeselectHandler
{
    [SerializeField]
    private GameObject selectionMark;
    [SerializeField] private Image selectionBar;
    [SerializeField] private TMP_Text selectionLabel;
    [SerializeField] private Selectable arrowOnlyControl;
    [SerializeField] private TitleSEController selectionSound;

    private Selectable.Transition previousTransition;

    private void OnEnable()
    {
        if (arrowOnlyControl != null)
        {
            previousTransition = arrowOnlyControl.transition;
            arrowOnlyControl.transition = Selectable.Transition.None;
        }

        EventSystem eventSystem = EventSystem.current;
        SetSelected(eventSystem != null && eventSystem.currentSelectedGameObject == gameObject);
    }

    private void OnDisable()
    {
        // 非表示になった項目には EventSystem の選択解除イベントが届かない。
        SetSelected(false);
        if (arrowOnlyControl != null)
            arrowOnlyControl.transition = previousTransition;
    }

    public void OnSelect(BaseEventData eventData)
    {
        SetSelected(true);
        if (selectionSound != null)
            selectionSound.PlaySelectMove();
    }

    public void OnDeselect(BaseEventData eventData)
    {
        SetSelected(false);
    }

    private void SetSelected(bool selected)
    {
        if (selectionBar != null)
            selectionBar.enabled = selected;

        if (selectionLabel != null)
            selectionLabel.color = selected ? Color.white : Color.black;

        if (selectionMark != null)
        {
            selectionMark.SetActive(selected);
        }
    }
}