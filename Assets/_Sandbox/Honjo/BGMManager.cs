
using UnityEngine;
using UnityEngine.SceneManagement;
using System.Collections;

/// <summary>
/// シーンに応じたBGMの再生・切り替え・フェードアウトを管理するクラス。
/// </summary>
public class BGMManager : MonoBehaviour
{
    // シングルトン設定
    public static BGMManager instance;

    [System.Serializable]
    public struct AudioClipList
    {
        [Header("対象シーン名")]
        public string sceneName;

        [Header("BGM")]
        public AudioClip introClip;
        public AudioClip mainClip;
    }

    [Header("BGM設定")]
    [SerializeField] private AudioClipList[] audioClipList;

    [Header("フェード設定")]
    [SerializeField] private float fadeOutDuration = 2.0f;

    [Header("AudioSource")]
    [SerializeField] private AudioSource audioSource;

    // 現在再生しているBGM
    private AudioClip currentMainClip;

    // 現在のフェード処理
    private Coroutine fadeCoroutine;

    // 現在のイントロ再生処理
    private Coroutine introCoroutine;

    // シーン遷移イベントの重複登録防止
    private bool isInitialized = false;


    private void Awake()
    {
        // シングルトン
        if (instance == null)
        {
            instance = this;
            DontDestroyOnLoad(gameObject);
        }
        else
        {
            Destroy(gameObject);
            return;
        }

        // AudioSourceの取得
        if (audioSource == null)
        {
            audioSource = GetComponent<AudioSource>();
        }

        // 初期設定
        audioSource.loop = false;
        audioSource.playOnAwake = false;
        audioSource.volume = 1.0f;
    }


    private void Start()
    {
        // 現在のシーンのBGMを再生
        ChangeBGM(SceneManager.GetActiveScene().name);
    }


    private void OnEnable()
    {
        if (!isInitialized)
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            isInitialized = true;
        }
    }


    private void OnDisable()
    {
        if (isInitialized)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            isInitialized = false;
        }
    }


    /// <summary>
    /// シーン読み込み完了時に呼び出される。
    /// </summary>
    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        ChangeBGM(scene.name);
    }


    /// <summary>
    /// シーン名に応じてBGMを変更する。
    /// </summary>
    private void ChangeBGM(string sceneName)
    {
        AudioClipList? targetBGM = FindBGM(sceneName);

        // 中継ロード画面から同じBGMのシーンへ遷移する場合は、
        // 再生中のBGMとイントロ切り替えをそのまま維持する。
        // ロード画面自体にBGM設定がある場合は従来通り処理する。
        if (sceneName == "LoadScene" && targetBGM == null && currentMainClip != null)
        {
            AudioClipList? nextBGM = FindBGM(SceneLoader.NextSceneName);
            if (nextBGM.HasValue && nextBGM.Value.mainClip == currentMainClip)
            {
                return;
            }
        }

        // BGM設定がないシーン
        if (targetBGM == null || targetBGM.Value.mainClip == null)
        {
            // 再生中のBGMをフェードアウト
            if (audioSource.isPlaying)
            {
                StopIntro();
                StartFadeOut();
            }

            return;
        }

        AudioClipList bgm = targetBGM.Value;

        // 新しいシーンでBGMを再生するなら、同じ曲でも先に
        // フェードアウトを中断し、後から停止されるのを防ぐ。
        bool wasFading = fadeCoroutine != null;
        StopFade();

        if (currentMainClip == bgm.mainClip)
        {
            bool playingMain = audioSource.isPlaying &&
                               audioSource.clip == bgm.mainClip;
            bool playingIntro = audioSource.isPlaying &&
                                introCoroutine != null &&
                                bgm.introClip != null &&
                                audioSource.clip == bgm.introClip;

            if (playingMain || playingIntro)
            {
                if (wasFading)
                {
                    audioSource.volume = 1.0f;
                }

                // 同じ曲の再生位置を維持する。
                return;
            }

            // 停止済み、またはイントロ切り替えが中断されている場合は、
            // 下の通常再生処理で復帰する。
        }

        // イントロを中断
        StopIntro();

        // 新しいBGMに切り替え
        currentMainClip = bgm.mainClip;

        // イントロが存在する場合
        if (bgm.introClip != null)
        {
            introCoroutine = StartCoroutine(
                PlayIntro(bgm.introClip, bgm.mainClip)
            );
        }
        else
        {
            // イントロなしでループ再生
            audioSource.clip = bgm.mainClip;
            audioSource.loop = true;
            audioSource.volume = 1.0f;
            audioSource.Play();
        }
    }


    private AudioClipList? FindBGM(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName) || audioClipList == null)
        {
            return null;
        }

        foreach (var data in audioClipList)
        {
            if (data.sceneName == sceneName)
            {
                return data;
            }
        }

        return null;
    }


    /// <summary>
    /// イントロ再生後にメインループへ切り替える。
    /// </summary>
    private IEnumerator PlayIntro(AudioClip intro, AudioClip main)
    {
        audioSource.Stop();

        audioSource.clip = intro;
        audioSource.loop = false;
        audioSource.volume = 1.0f;
        audioSource.Play();

        // イントロ終了まで待機
        yield return new WaitForSecondsRealtime(intro.length);

        // 再生対象が変更されていないか確認
        if (currentMainClip != main)
        {
            yield break;
        }

        // メインループ再生
        audioSource.clip = main;
        audioSource.loop = true;
        audioSource.Play();

        introCoroutine = null;
    }


    /// <summary>
    /// BGMをフェードアウトする。
    /// </summary>
    private void StartFadeOut()
    {
        StopFade();

        fadeCoroutine = StartCoroutine(FadeOut());
    }


    private IEnumerator FadeOut()
    {
        float startVolume = audioSource.volume;
        float elapsedTime = 0.0f;

        while (elapsedTime < fadeOutDuration)
        {
            elapsedTime += Time.unscaledDeltaTime;

            float t = Mathf.Clamp01(elapsedTime / fadeOutDuration);

            audioSource.volume = Mathf.Lerp(startVolume, 0.0f, t);

            yield return null;
        }

        audioSource.volume = 0.0f;
        audioSource.Stop();
        audioSource.clip = null;

        currentMainClip = null;
        fadeCoroutine = null;
    }


    /// <summary>
    /// フェードアウトを停止する。
    /// </summary>
    private void StopFade()
    {
        if (fadeCoroutine != null)
        {
            StopCoroutine(fadeCoroutine);
            fadeCoroutine = null;
        }
    }


    /// <summary>
    /// イントロ再生を停止する。
    /// </summary>
    private void StopIntro()
    {
        if (introCoroutine != null)
        {
            StopCoroutine(introCoroutine);
            introCoroutine = null;
        }
    }

    /// <summary>
    /// 現在のBGMをフェードアウトする。
    /// </summary>
    public void FadeOutBGM()
    {
        StopIntro();

        if (audioSource.isPlaying)
        {
            StartFadeOut();
        }
    }

    /// <summary>
    /// 現在のシーンに対応するBGMを再開する。
    /// </summary>
    public void ResumeBGM()
    {
        StopFade();
        StopIntro();

        audioSource.Stop();
        audioSource.volume = 1.0f;

        currentMainClip = null;

        ChangeBGM(SceneManager.GetActiveScene().name);
    }
}
