using UnityEngine;

/// <summary>
/// タイトル画面で使用するSEを管理するクラス。
/// </summary>
public class TitleSEController : MonoBehaviour
{
    [Header("AudioSource")]
    [SerializeField] private AudioSource m_audioSource;

    [Header("SEアセット")]
    [SerializeField] private AudioClip m_selectMoveSE;
    [SerializeField] private AudioClip m_volumePreviewSE;
    [SerializeField] private AudioClip m_pauseOpenSE;
    [SerializeField] private AudioClip m_cancelSE;
    [SerializeField] private AudioClip m_confirmSE;

    /// <summary>
    /// SEを再生する。
    /// </summary>
    private void PlaySE(AudioClip clip)
    {
        if (clip == null || m_audioSource == null)
            return;

        m_audioSource.PlayOneShot(clip);
    }

    public void PlaySelectMove()
    {
        PlaySE(m_selectMoveSE);
    }

    public void PlayVolumePreview()
    {
        PlaySE(m_volumePreviewSE);
    }

    public void PlayPauseOpen()
    {
        PlaySE(m_pauseOpenSE);
    }

    public void PlayCancel()
    {
        PlaySE(m_cancelSE);
    }

    public void PlayConfirm()
    {
        PlaySE(m_confirmSE);
    }
}
