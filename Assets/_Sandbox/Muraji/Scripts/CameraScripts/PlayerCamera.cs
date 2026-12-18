using UnityEngine;

[DefaultExecutionOrder(100)]
public class PlayerCamera : MonoBehaviour
{
    private const float MIN_FOLLOW_PERCENT = 0.01f;
    private const float MAX_FOLLOW_PERCENT = 1f;
    private const float REFERENCE_FRAME_RATE = 60f;

    [Header("カメラデータ")]
    [Tooltip("オフセット、追従率、食い込み時のズームを設定したCameraDataを指定してください。")]
    [SerializeField]
    private CameraData cameraData;

    [Header("プレイヤー")]
    [Tooltip("追従するプレイヤーのSensorPlayerControllerを指定してください。")]
    [SerializeField]
    private SensorPlayerController playerController;

    [Tooltip("同じプレイヤーの食い込み処理を指定してください。未設定なら自動取得します。")]
    [SerializeField]
    private SensorChainsawDigging chainsawDigging;

    [Tooltip("追従対象のアクセルです。空欄ならPlayer Controllerのオブジェクトと子階層から探します。")]
    [SerializeField] private ChainsawAccelerator chainsawAccelerator;

    [Header("エリア制限")]
    [Tooltip("カメラの表示範囲を収めるエリアのColliderを登録してください。")]
    [SerializeField]
    private Collider[] cameraAreas;

    [Tooltip("オンなら画面をエリア内へ収めます。オフセットが反映されない原因を調べる場合だけ、一時的にオフにして比較してください。エリア判定とリスポーン用のエリア番号は維持します。")]
    [SerializeField] private bool useAreaPositionLimit = true;

    [Header("オフセットの確認（実行中に自動更新）")]
    [Tooltip("カメラが参照している食い込み状態です。壁登り中はWallになります。")]
    [SerializeField] private ChainsawSurface debugSurface;
    [Tooltip("今回SOから読み取ったオフセットです。壁登り中はWall Offsetと一致します。")]
    [SerializeField] private Vector2 debugSelectedOffset;
    [Tooltip("エリア制限を適用する前の目標位置です。")]
    [SerializeField] private Vector3 debugTargetBeforeLimit;
    [Tooltip("エリア制限を適用した後の目標位置です。実際の位置は追従率でここへ近づきます。")]
    [SerializeField] private Vector3 debugTargetAfterLimit;
    [Tooltip("エリア制限によって目標位置が変わった場合にオンになります。")]
    [SerializeField] private bool debugAreaLimited;

    private Camera targetCamera;
    private Rigidbody playerBody;
    private bool beforeFirstCameraStart;
    private bool initialFollowPoseCaptured;
    private Vector3 initialFollowPosition;
    private Quaternion initialFollowRotation;
    private PlayerInputHandler arrivalInput;
    private float normalOrthographicSize;
    private enum DiggingZoomMode { Normal, Accelerator, Enemy, WeakHit }

    private float diggingZoomVelocity;
    private DiggingZoomMode diggingZoomMode;
    private float diggingZoomStartSize;
    private float diggingZoomProgress = 1f;
    private float diggingZoomTransitionTime;
    private AnimationCurve diggingZoomTransitionCurve;
    private bool weakHitZoomActive;
    private float weakHitZoomHoldRemaining;
    private Collider currentArea;
    private float smoothedFacingDirection;
    // 登録されているエリア数を公開する。
    public int AreaCount => cameraAreas != null ? cameraAreas.Length : 0;

    // 必要な参照を確認し、初期位置と左右の視野方向を設定する。
    private void Awake()
    {
        if (cameraData == null)
        {
            Debug.LogError(
                "PlayerCameraのCamera DataにCameraDataアセットを設定してください。",
                this);

            enabled = false;
            return;
        }

        targetCamera = GetComponent<Camera>();

        if (targetCamera == null)
        {
            Debug.LogError(
                "PlayerCameraにはCameraコンポーネントが必要です。",
                this);

            enabled = false;
            return;
        }

        if (!targetCamera.orthographic)
        {
            Debug.LogError(
                "PlayerCameraはOrthographic Cameraを前提としています。",
                this);

            enabled = false;
            return;
        }

        if (playerController == null)
        {
            Debug.LogError(
                "PlayerCameraのPlayer Controllerを設定してください。",
                this);

            enabled = false;
            return;
        }

        if (chainsawDigging == null)
        {
            chainsawDigging =
                playerController.GetComponent<SensorChainsawDigging>();
        }

        if (chainsawDigging == null)
        {
            Debug.LogError(
                "PlayerCameraのChainsaw Diggingに、プレイヤーの食い込み処理を設定してください。",
                this);

            enabled = false;
            return;
        }

        // 別プレイヤーの状態を参照している場合、設定を修正できるよう通知する。
        if (chainsawDigging != playerController.GetComponent<SensorChainsawDigging>())
        {
            Debug.LogWarning(
                "PlayerCameraのChainsaw DiggingがPlayer Controllerと一致していません。"
                + "同じプレイヤーのSensorChainsawDiggingを指定してください。",
                this);
        }

        if (chainsawAccelerator == null)
        {
            chainsawAccelerator = playerController.GetComponentInChildren<ChainsawAccelerator>(true);
        }

        playerBody = playerController.GetComponent<Rigidbody>();
        normalOrthographicSize = targetCamera.orthographicSize;
        smoothedFacingDirection =
            playerController.FacingDirection;

        currentArea = FindPlayerArea(
            playerController.transform.position);

        // 接地判定の初回更新前なので、初期配置には通常設定を使用する。
        Vector3 initialPosition =
            CalculateFollowTargetPosition(cameraData.followOffset);

        // 初期位置のみ即座に設定する。
        transform.position = initialPosition;

        // 到着演出でカメラが移動する前の、通常追従の基準を保存する。
        // ParallaxLayerRig.Startの時点ではCameraSpawnControllerにより上書きされている。
        initialFollowPosition = initialPosition;
        initialFollowRotation = transform.rotation;
        initialFollowPoseCaptured = true;
        beforeFirstCameraStart = true;
    }

    // 背景の初期配置を通常追従の位置・向きに対応付ける。演出や復活で更新しない。
    internal bool TryGetInitialFollowPose(out Vector3 position, out Quaternion rotation)
    {
        position = initialFollowPosition;
        rotation = initialFollowRotation;
        return initialFollowPoseCaptured;
    }

    // 最初に通常の追従を開始した後は、別の用途の無効化を到着演出として扱わない。
    private void Start() => beforeFirstCameraStart = false;

    // ピクセル描画用カメラがLateUpdateで投影設定をコピーする前に、画角を更新する。
    private void Update()
    {
        float deltaTime = Time.deltaTime;
        if (deltaTime <= 0f || cameraData == null || targetCamera == null || !targetCamera.orthographic ||
            normalOrthographicSize <= 0f)
        {
            return;
        }

        DiggingZoomMode nextMode = GetDiggingZoomMode();
        if (nextMode != DiggingZoomMode.WeakHit)
            weakHitZoomActive = false;

        if (nextMode != diggingZoomMode)
        {
            ConfigureZoomTransition(nextMode);

            // 解除の途中で再び食い込んだ場合も、今映っている画角から補間を始める。
            diggingZoomMode = nextMode;
            diggingZoomStartSize = targetCamera.orthographicSize;
            diggingZoomProgress = 0f;
            diggingZoomVelocity = 0f;
        }

        float targetSize = GetDiggingZoomTargetSize();
        if (diggingZoomProgress < 1f)
        {
            diggingZoomProgress = diggingZoomTransitionTime <= 0f
                ? 1f
                : Mathf.Min(1f, diggingZoomProgress + deltaTime / diggingZoomTransitionTime);

            if (diggingZoomProgress >= 1f)
            {
                targetCamera.orthographicSize = targetSize;
            }
            else if (diggingZoomTransitionCurve != null && diggingZoomTransitionCurve.length > 0)
            {
                float blend = Mathf.Clamp01(diggingZoomTransitionCurve.Evaluate(diggingZoomProgress));
                targetCamera.orthographicSize = Mathf.Lerp(diggingZoomStartSize, targetSize, blend);
            }
            else
            {
                targetCamera.orthographicSize = Mathf.SmoothStep(diggingZoomStartSize, targetSize, diggingZoomProgress);
            }
            return;
        }

        // 寄り切った後から保持時間を数え、短い保持時間でも目標画角を描画する。
        if (diggingZoomMode == DiggingZoomMode.WeakHit)
        {
            weakHitZoomHoldRemaining -= deltaTime;
            if (weakHitZoomHoldRemaining <= 0f)
                weakHitZoomActive = false;
        }

        float smoothTime = diggingZoomMode switch
        {
            DiggingZoomMode.Enemy => cameraData.enemyDiggingZoomInTime,
            DiggingZoomMode.WeakHit => cameraData.weakAttackHitZoomInTime,
            _ => cameraData.diggingZoomSmoothTime
        };
        if (smoothTime <= 0f || Mathf.Abs(targetCamera.orthographicSize - targetSize) < 0.0001f)
        {
            targetCamera.orthographicSize = targetSize;
            diggingZoomVelocity = 0f;
            return;
        }

        // 切り替え完了後のアクセル値や、Inspectorから調整した拡大率の変化をなめらかに反映する。
        targetCamera.orthographicSize = Mathf.SmoothDamp(
            targetCamera.orthographicSize, targetSize, ref diggingZoomVelocity,
            smoothTime, Mathf.Infinity, deltaTime);
    }

    // 寄る状態の開始時間を優先し、戻るときは直前の状態の解除時間と補間カーブを使う。
    private void ConfigureZoomTransition(DiggingZoomMode nextMode)
    {
        diggingZoomTransitionCurve = cameraData.enemyDiggingZoomCurve;
        if (nextMode == DiggingZoomMode.Enemy)
            diggingZoomTransitionTime = cameraData.enemyDiggingZoomInTime;
        else if (nextMode == DiggingZoomMode.WeakHit)
            diggingZoomTransitionTime = cameraData.weakAttackHitZoomInTime;
        else if (diggingZoomMode == DiggingZoomMode.Enemy)
            diggingZoomTransitionTime = cameraData.enemyDiggingZoomOutTime;
        else if (diggingZoomMode == DiggingZoomMode.WeakHit)
            diggingZoomTransitionTime = cameraData.weakAttackHitZoomOutTime;
        else
        {
            diggingZoomTransitionTime = cameraData.diggingZoomSmoothTime;
            diggingZoomTransitionCurve = null;
        }
    }

    // 通常の敵食い込みを優先し、弱攻撃が当たった後は専用のズームを選ぶ。
    private DiggingZoomMode GetDiggingZoomMode()
    {
        bool isDigging = chainsawDigging != null && chainsawDigging.isActiveAndEnabled && chainsawDigging.IsDigging;
        bool isEnemyDigging = isDigging && chainsawDigging.Surface == ChainsawSurface.Enemy;
        if (isEnemyDigging && !chainsawDigging.IsWeakEnemyAttack)
            return DiggingZoomMode.Enemy;

        if (weakHitZoomActive && cameraData.weakAttackHitZoomMagnification > 1f)
            return DiggingZoomMode.WeakHit;

        if (!isDigging)
            return DiggingZoomMode.Normal;

        if (isEnemyDigging && cameraData.useEnemyDiggingZoomForWeakAttack)
            return DiggingZoomMode.Enemy;

        return chainsawAccelerator != null && chainsawAccelerator.isActiveAndEnabled
            ? DiggingZoomMode.Accelerator : DiggingZoomMode.Normal;
    }

    // 通常のOrthographic Sizeを基準に、選択中のズームの目標値を求める。
    private float GetDiggingZoomTargetSize()
    {
        if (diggingZoomMode == DiggingZoomMode.Enemy)
            return normalOrthographicSize / Mathf.Max(1f, cameraData.enemyDiggingZoomMagnification);

        if (diggingZoomMode == DiggingZoomMode.WeakHit)
            return normalOrthographicSize / Mathf.Max(1f, cameraData.weakAttackHitZoomMagnification);

        if (diggingZoomMode != DiggingZoomMode.Accelerator)
            return normalOrthographicSize;

        float ratio = chainsawAccelerator.PowerRatio;
        AnimationCurve curve = cameraData.diggingZoomCurve;
        float zoom = curve != null && curve.length > 0 ? Mathf.Clamp01(curve.Evaluate(ratio)) : ratio;
        return normalOrthographicSize * Mathf.Lerp(1f, Mathf.Max(1f, cameraData.diggingZoomMultiplier), zoom);
    }

    // 復活や無効化のときに、通常の画角へ戻して補間状態を消す。
    private void ResetDiggingZoom()
    {
        if (targetCamera != null && normalOrthographicSize > 0f)
            targetCamera.orthographicSize = normalOrthographicSize;

        diggingZoomMode = DiggingZoomMode.Normal;
        diggingZoomStartSize = normalOrthographicSize;
        diggingZoomProgress = 1f;
        diggingZoomTransitionTime = 0f;
        diggingZoomTransitionCurve = null;
        diggingZoomVelocity = 0f;
        weakHitZoomActive = false;
        weakHitZoomHoldRemaining = 0f;
    }

    // カメラが有効な間だけ、弱攻撃の命中通知を受け取る。
    private void OnEnable()
    {
        ChainsawAttack.WeakAttackHit += OnWeakAttackHit;
        // CameraSpawnControllerは到着Tween完了後にこのカメラを有効に戻す。
        if (arrivalInput != null) arrivalInput.ReleaseStageArrivalInput(this);
        arrivalInput = null;
    }

    // 追従先の弱攻撃が当たったときに寄り始め、連続ヒットなら今の寄りを保つ。
    private void OnWeakAttackHit(SensorPlayerController controller)
    {
        if (controller == null || !UsesPlayer(controller) || cameraData == null ||
            cameraData.weakAttackHitZoomMagnification <= 1f)
            return;

        weakHitZoomActive = true;
        weakHitZoomHoldRemaining = Mathf.Max(0f, cameraData.weakAttackHitZoomHoldTime);
    }

    // カメラを無効にするときに、現在のズームを初期値へ戻す。
    private void OnDisable()
    {
        ChainsawAttack.WeakAttackHit -= OnWeakAttackHit;
        ResetDiggingZoom();
        LockInputForStageArrival();
    }

    // 到着演出が初期化中の追従カメラを停止した時点で、対応するプレイヤーの操作を止める。
    private void LockInputForStageArrival()
    {
        if (!beforeFirstCameraStart || !gameObject.activeInHierarchy || playerController == null ||
            !playerController.TryGetComponent(out PlayerInputHandler playerInput))
            return;

        foreach (CameraSpawnController arrival in FindObjectsByType<CameraSpawnController>(FindObjectsSortMode.None))
        {
            if (!arrival.isActiveAndEnabled || arrival.gameObject.scene != gameObject.scene) continue;
            arrivalInput = playerInput;
            arrivalInput.LockStageArrivalInput(this, arrival);
            return;
        }
    }

    // 描画前にプレイヤーの表示位置へ追従する。パララックスカメラはこの後に更新する。
    private void LateUpdate()
    {
        if (cameraData == null ||
            playerController == null ||
            chainsawDigging == null)
        {
            return;
        }

        UpdateCurrentArea();

        GetFollowSettings(
            out Vector2 offset,
            out float followPercent);

        // 振り向きによる視野方向の切り替えを、専用の率でなめらかにする。
        float directionInterpolation =
            CalculateInterpolation(
                cameraData.directionChangePercent,
                Time.deltaTime);

        smoothedFacingDirection = Mathf.Lerp(
            smoothedFacingDirection,
            playerController.FacingDirection,
            directionInterpolation);

        Vector3 targetPosition =
            CalculateFollowTargetPosition(offset);

        // 現在の状態に対応した追従率で、目標位置へ近づける。
        float positionInterpolation =
            CalculateInterpolation(
                followPercent,
                Time.deltaTime);

        transform.position = Vector3.Lerp(
            transform.position,
            targetPosition,
            positionInterpolation);
    }


    // エリア番号に対応する、有効なColliderを取得する。
    public Collider GetRespawnArea(int areaNumber)
    {
        int areaIndex = areaNumber - 1;

        if (cameraAreas == null ||
            areaIndex < 0 ||
            areaIndex >= cameraAreas.Length)
        {
            return null;
        }

        Collider area = cameraAreas[areaIndex];

        if (area == null ||
            !area.enabled ||
            !area.gameObject.activeInHierarchy)
        {
            return null;
        }

        return area;
    }

    // 死亡した瞬間の位置でエリアを更新し、1始まりのエリア番号を返す。
    // エリア外では既存仕様と同じく直前のエリアを使用する。
    public int GetRespawnAreaNumber()
    {
        if (playerController == null)
            return 0;

        UpdateCurrentArea();

        for (int areaIndex = 0; areaIndex < AreaCount; areaIndex++)
        {
            Collider area = GetRespawnArea(areaIndex + 1);

            if (area != null && area == currentArea)
                return areaIndex + 1;
        }

        return 0;
    }

    // 復活先のエリアと向きを反映し、補間せずにカメラを即時配置する。
    public bool SnapToRespawnArea(int areaNumber)
    {
        Collider area = GetRespawnArea(areaNumber);

        if (area == null ||
            targetCamera == null ||
            playerController == null ||
            cameraData == null ||
            chainsawDigging == null)
        {
            return false;
        }

        currentArea = area;

        // 死亡前の視野方向を残さず、復活時の向きへ即座に合わせる。
        smoothedFacingDirection = playerController.FacingDirection;

        // 通常のカメラ更新と同じ条件でオフセットを取得する。
        GetFollowSettings(out Vector2 offset, out _);

        ResetDiggingZoom();

        // このメソッド内で使用するローカル変数として宣言する。
        Vector3 targetPosition = CalculateFollowTargetPosition(offset);

        transform.position = targetPosition;

        return true;
    }

    // カメラとリスポーン処理が、同じプレイヤーを参照しているか確認する。
    public bool UsesPlayer(SensorPlayerController controller)
    {
        return playerController == controller;
    }

    // 地形の面に沿って実際に移動している間だけ、連続する揺れの位置差分を返す。
    internal bool TryGetDiggingShakeOffset(out Vector3 offset)
    {
        offset = Vector3.zero;
        if (!isActiveAndEnabled || Time.timeScale <= 0f || cameraData == null ||
            playerController == null || !playerController.isActiveAndEnabled ||
            playerBody == null || playerBody.isKinematic || chainsawDigging == null ||
            !chainsawDigging.IsMovementDigging || cameraData.diggingShakeMagnitude <= 0f ||
            cameraData.diggingShakeFrequency <= 0f)
        {
            return false;
        }

        Vector3 normal = chainsawDigging.SurfaceNormal;
        Vector3 tangent = new Vector3(normal.y, -normal.x, 0f).normalized;
        // 地形へ押し付ける速度は除外し、壁に止められている間も揺れを出さない。
        float travelSpeed = Mathf.Abs(Vector3.Dot(playerBody.linearVelocity, tangent));
        if (travelSpeed <= Mathf.Max(0f, cameraData.diggingShakeMinSpeed)) return false;

        float phase = Time.time * cameraData.diggingShakeFrequency;
        float x = Mathf.Clamp01(Mathf.PerlinNoise(phase, 0.37f)) * 2f - 1f;
        float y = Mathf.Clamp01(Mathf.PerlinNoise(0.73f, phase)) * 2f - 1f;
        offset = new Vector3(x, y, 0f) * cameraData.diggingShakeMagnitude;
        return true;
    }

    // 食い込み状態を優先し、それ以外は接地状態からSOの設定を選ぶ。
    // 補間途中の値や実行中の状態はSOへ書き込まない。
    private void GetFollowSettings(
        out Vector2 offset,
        out float followPercent)
    {
        offset = cameraData.followOffset;
        followPercent = cameraData.followPercent;

        if (chainsawDigging.isActiveAndEnabled)
        {
            switch (chainsawDigging.Surface)
            {
                case ChainsawSurface.Floor:
                    offset = cameraData.floorOffset;
                    followPercent = cameraData.floorFollowPercent;
                    return;

                case ChainsawSurface.Wall:
                    offset = cameraData.wallOffset;
                    followPercent = cameraData.wallFollowPercent;
                    return;

                case ChainsawSurface.Ceiling:
                    offset = cameraData.ceilingOffset;
                    followPercent = cameraData.ceilingFollowPercent;
                    return;

                case ChainsawSurface.Enemy:
                    // 敵食い込み専用の指定がないため、通常設定を使用する。
                    return;
            }
        }

        // 食い込んでいない未接地状態は、ジャンプ・落下ともに空中設定を使う。
        if (!playerController.IsGroundedForCamera)
        {
            offset = cameraData.airOffset;
            followPercent = cameraData.airFollowPercent;
        }
    }

    // 使用中の設定と制限前後の目標位置を記録し、必要な場合だけエリア制限を適用する。
    private Vector3 CalculateFollowTargetPosition(Vector2 offset)
    {
        debugSurface = chainsawDigging != null && chainsawDigging.isActiveAndEnabled
            ? chainsawDigging.Surface
            : ChainsawSurface.None;
        debugSelectedOffset = offset;
        debugTargetBeforeLimit = CalculateTargetPosition(offset);
        debugTargetAfterLimit = useAreaPositionLimit && currentArea != null
            ? ClampToCurrentArea(debugTargetBeforeLimit)
            : debugTargetBeforeLimit;
        debugAreaLimited =
            (debugTargetAfterLimit - debugTargetBeforeLimit).sqrMagnitude > 0.000001f;

        return debugTargetAfterLimit;
    }

    // Xは左右の視野方向、Yは高さだけを使い、目標位置を計算する。
    private Vector3 CalculateTargetPosition(Vector2 offset)
    {
        Vector3 position =
            playerController.transform.position;

        position.x += offset.x * smoothedFacingDirection;

        // 左右の向きによって高さが変化しないよう、Yには向きを加算しない。
        position.y += offset.y;

        // カメラの奥行きは現在位置を維持する。
        position.z = transform.position.z;

        return position;
    }

    // 現在のエリアを維持し、外へ出た場合は次のエリアを探す。
    private void UpdateCurrentArea()
    {
        Vector3 playerPosition =
            playerController.transform.position;

        if (currentArea != null &&
            currentArea.enabled &&
            currentArea.gameObject.activeInHierarchy &&
            currentArea.bounds.Contains(playerPosition))
        {
            return;
        }

        Collider nextArea =
            FindPlayerArea(playerPosition);

        // 次のエリアが見つからない場合は、従来どおり直前のエリアを保持する。
        if (nextArea != null)
        {
            currentArea = nextArea;
        }
    }

    // プレイヤーを含む有効なカメラエリアを登録順に探す。
    private Collider FindPlayerArea(Vector3 playerPosition)
    {
        if (cameraAreas == null)
        {
            return null;
        }

        for (int areaIndex = 0;
             areaIndex < cameraAreas.Length;
             areaIndex++)
        {
            Collider area = cameraAreas[areaIndex];

            if (area == null ||
                !area.enabled ||
                !area.gameObject.activeInHierarchy)
            {
                continue;
            }

            if (area.bounds.Contains(playerPosition))
            {
                return area;
            }
        }

        return null;
    }

    // カメラの表示サイズを考慮し、目標位置を現在のエリア内へ制限する。
    private Vector3 ClampToCurrentArea(Vector3 position)
    {
        Bounds areaBounds = currentArea.bounds;

        float cameraHalfHeight =
            targetCamera.orthographicSize;

        float cameraHalfWidth =
            cameraHalfHeight * targetCamera.aspect;

        float minX =
            areaBounds.min.x + cameraHalfWidth;

        float maxX =
            areaBounds.max.x - cameraHalfWidth;

        float minY =
            areaBounds.min.y + cameraHalfHeight;

        float maxY =
            areaBounds.max.y - cameraHalfHeight;

        // 表示範囲がエリアより大きい軸は、エリア中央に固定する。
        if (minX > maxX)
        {
            minX = areaBounds.center.x;
            maxX = minX;
        }

        if (minY > maxY)
        {
            minY = areaBounds.center.y;
            maxY = minY;
        }

        position.x = Mathf.Clamp(
            position.x,
            minX,
            maxX);

        position.y = Mathf.Clamp(
            position.y,
            minY,
            maxY);

        return position;
    }

    // 60fps基準の追従率を、実際の更新間隔に対応する補間率へ変換する。
    private float CalculateInterpolation(
        float followPercent,
        float deltaTime)
    {
        float percent = Mathf.Clamp(
            followPercent,
            MIN_FOLLOW_PERCENT,
            MAX_FOLLOW_PERCENT);

        return 1f - Mathf.Pow(
            1f - percent,
            deltaTime * REFERENCE_FRAME_RATE);
    }
}
