using UnityEngine;
using UnityEngine.EventSystems;

public class OptionsMenuController : MonoBehaviour
{
    [Header("Menu")]
    [SerializeField]
    private GameObject menuVisualRoot;

    [Header("First Selected")]
    [SerializeField]
    private GameObject firstSelected;

    private void Start()
    {
        if (menuVisualRoot != null)
        {
            menuVisualRoot.SetActive(false);
        }
    }

    // ポーズ画面から設定を開く
    public void OpenFromPause()
    {
        if (menuVisualRoot == null)
            return;

        menuVisualRoot.SetActive(true);

        if (EventSystem.current != null &&
            firstSelected != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
            EventSystem.current.SetSelectedGameObject(firstSelected);
        }
    }

    // 設定を閉じてポーズ画面へ戻るとき
    public void CloseFromPause()
    {
        SettingsManager.Instance?.Save();

        if (menuVisualRoot != null)
        {
            menuVisualRoot.SetActive(false);
        }

        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }
    }
}