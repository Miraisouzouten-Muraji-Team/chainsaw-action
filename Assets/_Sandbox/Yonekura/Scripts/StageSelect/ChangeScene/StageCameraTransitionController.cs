using System;
using DG.Tweening;
using UnityEngine;

/// <summary>
/// ステージセレクトからPlaySceneへカメラを引き継ぎ、遷移演出を管理する。
/// </summary>
[RequireComponent(typeof(Camera))]
public class StageCameraTransitionController : MonoBehaviour
{
    public static StageCameraTransitionController Instance { get; private set; }

    [Header("カメラ")]
    [SerializeField]
    private Camera transitionCamera;

    [Header("出発時の加速")]
    [Tooltip("カメラの加速度です。")]
    [SerializeField, Min(0.1f)]
    private float acceleration = 20f;

    [Tooltip("出発時の最高速度です。")]
    [SerializeField, Min(0.1f)]
    private float maxSpeed = 25f;

    [Tooltip("PlaySceneへ切り替えるまでに必要な最低移動時間です。")]
    [SerializeField, Min(0.01f)]
    private float minimumDepartureDuration = 0.1f;

    private float currentSpeed;
    private float departureElapsed;

    private bool isDeparting;
    private bool isDepartureReady;

    private Tween arrivalTween;

    /// <summary>
    /// 出発時の最低移動時間が経過したかどうかを取得する。
    /// </summary>
    public bool IsDepartureReady => isDepartureReady;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        if (transitionCamera == null)
            transitionCamera = GetComponent<Camera>();
    }

    private void Update()
    {
        if (!isDeparting)
            return;

        float deltaTime = Time.unscaledDeltaTime;

        departureElapsed += deltaTime;

        // 時間経過に合わせてカメラの速度を上げる。
        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            maxSpeed,
            acceleration * deltaTime);

        transform.position +=
            transform.forward * currentSpeed * deltaTime;

        if (departureElapsed >= minimumDepartureDuration)
            isDepartureReady = true;
    }

    /// <summary>
    /// カメラをシーン間で維持し、出発時の移動を開始する。
    /// </summary>
    public bool BeginDeparture()
    {
        if (isDeparting || transitionCamera == null)
            return false;

        // DontDestroyOnLoadはルートオブジェクトに対して使用する。
        if (transform.parent != null)
        {
            Debug.LogError(
                "遷移用カメラはHierarchyのルートに配置してください。",
                this);

            return false;
        }

        DontDestroyOnLoad(gameObject);

        // PlaySceneのMain Cameraとタグが重複しないようにする。
        if (CompareTag("MainCamera"))
            gameObject.tag = "Untagged";

        currentSpeed = 0f;
        departureElapsed = 0f;

        isDepartureReady = false;
        isDeparting = true;

        return true;
    }

    /// <summary>
    /// 指定したカメラの位置と向きへ移動し、到着時に処理を実行する。
    /// </summary>
    public void BeginArrival(
        Transform destination,
        float duration,
        Action onComplete)
    {
        if (destination == null)
        {
            Debug.LogError("カメラの到着先が設定されていません。", this);
            return;
        }

        isDeparting = false;

        arrivalTween?.Kill();

        Sequence sequence = DOTween.Sequence();

        sequence.Join(
            transform.DOMove(destination.position, duration)
                .SetEase(Ease.OutCubic));

        sequence.Join(
            transform.DORotateQuaternion(destination.rotation, duration)
                .SetEase(Ease.OutCubic));

        sequence.SetUpdate(true);

        sequence.OnComplete(() =>
        {
            arrivalTween = null;
            onComplete?.Invoke();
        });

        arrivalTween = sequence;
    }

    /// <summary>
    /// 遷移用カメラを停止し、破棄する。
    /// </summary>
    public void FinishAndDestroy()
    {
        arrivalTween?.Kill();
        arrivalTween = null;

        isDeparting = false;

        if (transitionCamera != null)
            transitionCamera.enabled = false;

        AudioListener audioListener = GetComponent<AudioListener>();

        if (audioListener != null)
            audioListener.enabled = false;

        if (Instance == this)
            Instance = null;

        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        arrivalTween?.Kill();

        if (Instance == this)
            Instance = null;
    }
}
