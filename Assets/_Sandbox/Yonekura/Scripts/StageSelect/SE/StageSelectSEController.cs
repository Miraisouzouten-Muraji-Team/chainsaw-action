using UnityEngine;

/// <summary>
/// ステージセレクト画面で使用するSEを管理するクラス。
/// </summary>
public class StageSelectSEController : MonoBehaviour
{
    [Header("AudioSource")]
    [Tooltip("SEを再生するAudioSourceです。")]
    [SerializeField] private AudioSource m_audioSource;

    [Header("SEアセット")]
    [Tooltip("カードを移動したときのSEです。")]
    [SerializeField] private AudioClip m_selectMoveSE;

    [Tooltip("ステージを決定したときのSEです。")]
    [SerializeField] private AudioClip m_confirmSE;

    [Tooltip("タイトルに戻るときのSEです。")]
    [SerializeField] private AudioClip m_cancelSE;

    /// <summary>
    /// SEを再生する。
    /// </summary>
    private void PlaySE(AudioClip clip)
    {
        if (clip == null || m_audioSource == null)
            return;

        m_audioSource.PlayOneShot(clip);
    }

    /// <summary>
    /// 選択移動SEを再生する。
    /// </summary>
    public void PlaySelectMove()
    {
        PlaySE(m_selectMoveSE);
    }

    /// <summary>
    /// 決定SEを再生する。
    /// </summary>
    public void PlayConfirm()
    {
        PlaySE(m_confirmSE);
    }

    /// <summary>
    /// 戻るSEを再生する。
    /// </summary>
    public void PlayCancel()
    {
        PlaySE(m_cancelSE);
    }
}
