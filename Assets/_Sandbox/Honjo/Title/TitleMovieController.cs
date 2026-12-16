
using System.Collections;
using UnityEngine;
using UnityEngine.Video;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

/// <summary>
/// タイトル画面の無操作時間を監視し、動画再生と復帰を管理するクラス。
/// </summary>
public class TitleMovieController : MonoBehaviour
{
    private enum TitleState
    {
        Title,
        Preparing,
        Movie,
        FadingToMovie,
        FadingToTitle
    }

    [Header("参照")]
    [SerializeField] private CanvasGroup m_titleCanvasGroup;
    [SerializeField] private CanvasGroup m_movieCanvasGroup;
    [SerializeField] private VideoPlayer m_videoPlayer;

    [Header("時間設定")]
    [Tooltip("無操作状態が続いた場合に動画を再生するまでの時間")]
    [SerializeField] private float m_idleTime = 30f;

    [Tooltip("動画終了後のフェード時間")]
    [SerializeField] private float m_fadeDuration = 1.5f;

    [Tooltip("動画開始時のフェード時間")]
    [SerializeField] private float m_movieStartFadeDuration = 0.1f;

    [Tooltip("動画準備の最大待機時間")]
    [SerializeField] private float m_prepareTimeout = 10f;

    [Tooltip("最初のフレーム描画の最大待機時間")]
    [SerializeField] private float m_frameReadyTimeout = 5f;

    [Header("入力設定")]
    [Tooltip("ゲームパッドのスティック・トリガーの入力閾値")]
    [SerializeField, Range(0.01f, 1f)]
    private float m_inputThreshold = 0.2f;

    [Tooltip("マウス移動を入力として扱う最低移動量")]
    [SerializeField] private float m_mouseMoveThreshold = 1f;

    private TitleState m_currentState = TitleState.Title;

    private float m_idleTimer;

    private Coroutine m_transitionCoroutine;

    private bool m_isFirstFrameReady;

    private void Awake()
    {
        if (m_videoPlayer != null)
        {
            m_videoPlayer.loopPointReached += OnMovieFinished;
            m_videoPlayer.sendFrameReadyEvents = true;
        }
    }

    private void Start()
    {
        InitializeTitle();
    }

    private void Update()
    {
        // 入力検知
        if (IsAnyInputDetected())
        {
            switch (m_currentState)
            {
                case TitleState.Title:
                    m_idleTimer = 0f;
                    break;

                case TitleState.Preparing:
                    // 動画準備中ならキャンセル
                    CancelPreparation();
                    break;

                case TitleState.Movie:
                case TitleState.FadingToMovie:
                    // 再生中・動画へのフェード中ならスキップ
                    BeginReturnToTitle();
                    break;
            }

            return;
        }

        // タイトル画面以外ではタイマーを進めない
        if (m_currentState != TitleState.Title)
        {
            return;
        }

        m_idleTimer += Time.unscaledDeltaTime;

        if (m_idleTimer >= m_idleTime)
        {
            PlayMovie();
        }
    }

    /// <summary>
    /// タイトル画面の初期化。
    /// </summary>
    private void InitializeTitle()
    {
        m_currentState = TitleState.Title;
        m_idleTimer = 0f;

        m_titleCanvasGroup.alpha = 1f;
        m_titleCanvasGroup.interactable = true;
        m_titleCanvasGroup.blocksRaycasts = true;

        m_movieCanvasGroup.alpha = 0f;
        m_movieCanvasGroup.interactable = false;
        m_movieCanvasGroup.blocksRaycasts = false;
    }

    /// <summary>
    /// キーボード・マウス・ゲームパッドの入力を検知する。
    /// </summary>
    private bool IsAnyInputDetected()
    {
        // キーボード
        if (Keyboard.current != null &&
            Keyboard.current.anyKey.wasPressedThisFrame)
        {
            return true;
        }

        // マウス
        if (Mouse.current != null)
        {
            Mouse mouse = Mouse.current;

            // マウス移動
            if (mouse.delta.ReadValue().sqrMagnitude >
                m_mouseMoveThreshold * m_mouseMoveThreshold)
            {
                return true;
            }

            // クリック
            if (mouse.leftButton.wasPressedThisFrame ||
                mouse.rightButton.wasPressedThisFrame ||
                mouse.middleButton.wasPressedThisFrame)
            {
                return true;
            }

            // ホイール
            if (mouse.scroll.ReadValue().sqrMagnitude > 0.01f)
            {
                return true;
            }
        }

        // ゲームパッド
        foreach (Gamepad gamepad in Gamepad.all)
        {
            // ボタン
            foreach (var control in gamepad.allControls)
            {
                if (control is ButtonControl button &&
                    button.wasPressedThisFrame)
                {
                    return true;
                }
            }

            // 左右スティック
            if (gamepad.leftStick.ReadValue().sqrMagnitude >
                m_inputThreshold * m_inputThreshold ||
                gamepad.rightStick.ReadValue().sqrMagnitude >
                m_inputThreshold * m_inputThreshold)
            {
                return true;
            }

            // トリガー
            if (gamepad.leftTrigger.ReadValue() > m_inputThreshold ||
                gamepad.rightTrigger.ReadValue() > m_inputThreshold)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 動画再生準備を開始する。
    /// </summary>
    private void PlayMovie()
    {
        if (m_currentState != TitleState.Title)
        {
            return;
        }

        m_currentState = TitleState.Preparing;
        m_idleTimer = 0f;

        m_isFirstFrameReady = false;

        // 古いフレーム通知を解除
        m_videoPlayer.frameReady -= OnFirstFrameReady;

        // RenderTextureをクリア
        ClearRenderTexture();

        // 動画の準備開始
        m_videoPlayer.Prepare();

        m_transitionCoroutine =
            StartCoroutine(PrepareAndPlayMovie());
    }

    /// <summary>
    /// RenderTextureを透明色でクリアする。
    /// </summary>
    private void ClearRenderTexture()
    {
        RenderTexture target = m_videoPlayer.targetTexture;

        if (target == null)
        {
            Debug.LogWarning("VideoPlayerのTarget Textureが設定されていません。");
            return;
        }

        RenderTexture previous = RenderTexture.active;

        RenderTexture.active = target;
        GL.Clear(true, true, Color.clear);

        RenderTexture.active = previous;
    }

    /// <summary>
    /// 動画準備と最初のフレーム描画を待つ。
    /// </summary>
    private IEnumerator PrepareAndPlayMovie()
    {
        float elapsedTime = 0f;

        // 動画準備完了を待つ
        while (!m_videoPlayer.isPrepared)
        {
            if (m_currentState != TitleState.Preparing)
            {
                yield break;
            }

            elapsedTime += Time.unscaledDeltaTime;

            if (elapsedTime >= m_prepareTimeout)
            {
                Debug.LogError("動画の準備がタイムアウトしました。");
                CancelPreparation();
                yield break;
            }

            yield return null;
        }

        // 最初のフレーム通知を登録
        m_isFirstFrameReady = false;
        m_videoPlayer.frameReady -= OnFirstFrameReady;
        m_videoPlayer.frameReady += OnFirstFrameReady;

        // 動画再生開始
        m_videoPlayer.Play();

        elapsedTime = 0f;

        // 最初のフレーム描画を待つ
        while (!m_isFirstFrameReady)
        {
            if (m_currentState != TitleState.Preparing)
            {
                yield break;
            }

            elapsedTime += Time.unscaledDeltaTime;

            if (elapsedTime >= m_frameReadyTimeout)
            {
                Debug.LogError("最初のフレーム描画がタイムアウトしました。");
                CancelPreparation();
                yield break;
            }

            yield return null;
        }

        // 最初のフレームを取得したらイベント解除
        m_videoPlayer.frameReady -= OnFirstFrameReady;

        // 動画へのフェードを開始
        m_currentState = TitleState.FadingToMovie;

        // BGMをフェードアウト
        if (BGMManager.instance != null)
        {
            BGMManager.instance.FadeOutBGM();
        }

        m_transitionCoroutine =
            StartCoroutine(FadeToMovie());
    }

    /// <summary>
    /// 最初のフレーム描画イベント。
    /// </summary>
    private void OnFirstFrameReady(VideoPlayer player, long frameIndex)
    {
        if (m_currentState != TitleState.Preparing)
        {
            return;
        }

        if (m_isFirstFrameReady)
        {
            return;
        }

        m_isFirstFrameReady = true;

        m_videoPlayer.frameReady -= OnFirstFrameReady;
    }

    /// <summary>
    /// 動画開始時のフェード。
    /// </summary>
    private IEnumerator FadeToMovie()
    {
        float duration = Mathf.Max(0f, m_movieStartFadeDuration);

        float elapsedTime = 0f;

        float startTitleAlpha = m_titleCanvasGroup.alpha;
        float startMovieAlpha = m_movieCanvasGroup.alpha;

        m_titleCanvasGroup.interactable = false;
        m_titleCanvasGroup.blocksRaycasts = false;

        m_movieCanvasGroup.interactable = false;
        m_movieCanvasGroup.blocksRaycasts = false;

        if (duration > 0f)
        {
            while (elapsedTime < duration)
            {
                if (m_currentState != TitleState.FadingToMovie)
                {
                    yield break;
                }

                elapsedTime += Time.unscaledDeltaTime;

                float t = Mathf.Clamp01(elapsedTime / duration);

                m_titleCanvasGroup.alpha =
                    Mathf.Lerp(startTitleAlpha, 0f, t);

                m_movieCanvasGroup.alpha =
                    Mathf.Lerp(startMovieAlpha, 1f, t);

                yield return null;
            }
        }

        m_titleCanvasGroup.alpha = 0f;
        m_movieCanvasGroup.alpha = 1f;

        // ここではPlay()しない！
        // PrepareAndPlayMovie()ですでに再生している。

        m_currentState = TitleState.Movie;
        m_transitionCoroutine = null;
    }

    /// <summary>
    /// 動画準備中のキャンセル。
    /// </summary>
    private void CancelPreparation()
    {
        if (m_currentState != TitleState.Preparing)
        {
            return;
        }

        if (m_transitionCoroutine != null)
        {
            StopCoroutine(m_transitionCoroutine);
            m_transitionCoroutine = null;
        }

        m_videoPlayer.frameReady -= OnFirstFrameReady;
        m_videoPlayer.Stop();

        m_isFirstFrameReady = false;

        // タイトル画面はまだ表示されたままなのでそのまま復帰
        InitializeTitle();
    }

    /// <summary>
    /// 動画終了イベント。
    /// </summary>
    private void OnMovieFinished(VideoPlayer player)
    {
        BeginReturnToTitle();
    }

    /// <summary>
    /// 動画スキップ・終了時の共通処理。
    /// </summary>
    private void BeginReturnToTitle()
    {
        if (m_currentState != TitleState.Movie &&
            m_currentState != TitleState.FadingToMovie)
        {
            return;
        }

        // 先に状態を変更して二重実行を防ぐ
        m_currentState = TitleState.FadingToTitle;

        if (m_transitionCoroutine != null)
        {
            StopCoroutine(m_transitionCoroutine);
            m_transitionCoroutine = null;
        }

        // 動画を停止
        m_videoPlayer.Stop();

        m_videoPlayer.frameReady -= OnFirstFrameReady;

        m_transitionCoroutine =
            StartCoroutine(FadeToTitle());
    }

    /// <summary>
    /// タイトル画面へのフェード。
    /// </summary>
    private IEnumerator FadeToTitle()
    {
        float duration = Mathf.Max(0f, m_fadeDuration);

        float elapsedTime = 0f;

        float startMovieAlpha = m_movieCanvasGroup.alpha;
        float startTitleAlpha = m_titleCanvasGroup.alpha;

        if (duration > 0f)
        {
            while (elapsedTime < duration)
            {
                elapsedTime += Time.unscaledDeltaTime;

                float t = Mathf.Clamp01(elapsedTime / duration);

                m_movieCanvasGroup.alpha =
                    Mathf.Lerp(startMovieAlpha, 0f, t);

                m_titleCanvasGroup.alpha =
                    Mathf.Lerp(startTitleAlpha, 1f, t);

                yield return null;
            }
        }

        m_movieCanvasGroup.alpha = 0f;
        m_titleCanvasGroup.alpha = 1f;

        m_titleCanvasGroup.interactable = true;
        m_titleCanvasGroup.blocksRaycasts = true;

        m_movieCanvasGroup.interactable = false;
        m_movieCanvasGroup.blocksRaycasts = false;

        // タイトル画面に復帰
        m_currentState = TitleState.Title;
        m_idleTimer = 0f;

        m_transitionCoroutine = null;

        // タイトルBGMを再開
        if (BGMManager.instance != null)
        {
            BGMManager.instance.ResumeBGM();
        }
    }

    private void OnDestroy()
    {
        if (m_videoPlayer != null)
        {
            m_videoPlayer.loopPointReached -= OnMovieFinished;
            m_videoPlayer.frameReady -= OnFirstFrameReady;
        }
    }
}
