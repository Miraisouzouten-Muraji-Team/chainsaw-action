using UnityEngine;
using UnityEngine.EventSystems;

public class PauseMenuSelectionIndicator :
    MonoBehaviour,
    ISelectHandler,
    IDeselectHandler
{
    [SerializeField]
    private GameObject selectionMark;

    private void OnEnable()
    {
        EventSystem eventSystem = EventSystem.current;
        SetSelected(eventSystem != null && eventSystem.currentSelectedGameObject == gameObject);
    }

    private void OnDisable()
    {
        // 非表示になった項目には EventSystem の選択解除イベントが届かない。
        SetSelected(false);
    }

    public void OnSelect(BaseEventData eventData)
    {
        SetSelected(true);
    }

    public void OnDeselect(BaseEventData eventData)
    {
        SetSelected(false);
    }

    private void SetSelected(bool selected)
    {
        if (selectionMark != null)
        {
            selectionMark.SetActive(selected);
        }
    }
}