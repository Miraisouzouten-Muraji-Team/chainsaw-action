using System;
using UnityEngine;

/// <summary>
/// 固定射撃EnemyのAttack State中に、照準予告と1回分のProjectile連射を実行する。
/// </summary>
/// <remarks>
/// Preparationでは照準と砲身を更新し、予備動作時間と砲身の回転完了を満たしてからBurstを開始する。
/// Burst中は砲身の向きと射撃の基準方向を固定する。
/// Burst完了後はUpdateAttackからtrueを返し、次の攻撃可否の再索敵をStateMachineへ委譲する。
/// </remarks>
[Serializable]
public sealed class TurretEnemyAttackStrategy :
    IEnemyAttackStrategy
{
    private const string BASE_MODEL_NAME = "turret";
    private const string SHOOTING_MODEL_NAME = "foundation";
    private const float MINIMUM_AIM_DIRECTION_SQR_MAGNITUDE = 0.000001f;
    private const float MINIMUM_HORIZONTAL_DIRECTION = 0.001f;
    private const float AIM_ALIGNMENT_TOLERANCE_DEGREES = 0.1f;

    [Header("射撃")]
    [Tooltip("このEnemyが使用する共通Projectile Shooter。")]
    [SerializeField]
    private EnemyProjectileShooter projectileShooter;

    [Header("射撃部分の追従")]
    [Tooltip("回転させる射撃部分を指定。このモデルではfoundationが射撃部分、turretが土台。土台やそれを含む親は指定しない。未設定ならfoundationを一意に特定した場合だけ使用する。")]
    [SerializeField]
    private Transform turretRotationTarget;

    [Tooltip("射撃部分の左右旋回と上下仰角の変化速度（度/秒）。0なら追従せず、照準と一致している場合だけ射撃する。")]
    [SerializeField, Min(0f)]
    private float rotationSpeedDegreesPerSecond = 90f;

    [Tooltip("砲身を水平から上に向けられる最大角度（度）。90度未満に制限して上下反転を防ぐ。")]
    [SerializeField, Range(0f, 89f)]
    private float maximumUpwardAngle = 75f;

    [Tooltip("砲身を水平から下に向けられる最大角度（度）。90度未満に制限して上下反転を防ぐ。")]
    [SerializeField, Range(0f, 89f)]
    private float maximumDownwardAngle = 75f;

    private TurretEnemyData enemyData;
    private GameObject enemyObject;

    private EnemyPlayerReference playerReference;

    private Vector3 preparedShotDirection;
    private float fallbackDirectionSign;
    private float preparationElapsedTime;

    private bool isPreparationActive;
    private bool isShooting;
    private bool hasPreparedShotDirection;
    private bool isAttackDirectionLocked;

    private float lastHorizontalFacingSign;
    private Quaternion initialTurretWorldRotation;
    private bool canRotateTurret;

    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject,
        Transform visualRoot)
    {
        this.enemyData =
            enemyData as TurretEnemyData
            ?? throw new InvalidOperationException(
                $"{nameof(TurretEnemyAttackStrategy)}には" +
                $"{nameof(TurretEnemyData)}が必要です。");

        this.enemyObject =
            enemyObject
            ? enemyObject
            : throw new ArgumentNullException(
                nameof(enemyObject));

        if (projectileShooter == null)
        {
            throw new InvalidOperationException(
                $"{nameof(TurretEnemyAttackStrategy)}の" +
                $"{nameof(EnemyProjectileShooter)}を設定してください。");
        }

        playerReference =
            new EnemyPlayerReference();

        playerReference.TryGetPlayerTransform(
            out _);

        projectileShooter.Initialize(
            enemyObject,
            playerReference);

        InitializeTurretRotation(visualRoot);
    }

    public void BeginPreparation(
        float initialAttackDirectionSign)
    {
        ResetRuntimeState();

        isPreparationActive = true;
        fallbackDirectionSign =
            initialAttackDirectionSign < 0f
                ? -1f
                : 1f;

        projectileShooter.ShowAim(GetPreparationTargetPosition());
    }

    public bool UpdatePreparation()
    {
        if (!isPreparationActive)
        {
            return true;
        }

        preparationElapsedTime += Time.fixedDeltaTime;

        // 回転対象が不正な場合は、砲身と無関係な方向への射撃を開始しない。
        if (!canRotateTurret || turretRotationTarget == null)
        {
            isPreparationActive = false;
            return true;
        }

        Vector3 targetPosition = GetPreparationTargetPosition();
        Vector3 aimDirection = GetLimitedAimDirection(targetPosition);
        bool isAligned = RotateTurretTowards(aimDirection);

        // 発射方向と同じXY平面・仰俯角制限をSceneの照準表示にも適用する。
        Vector3 firePosition = projectileShooter.FirePointPosition;
        Vector3 planarOffset = targetPosition - firePosition;
        planarOffset.z = 0f;
        float aimDistance = Mathf.Max(1f, planarOffset.magnitude);
        projectileShooter.ShowAim(firePosition + aimDirection * aimDistance);

        if (preparationElapsedTime < enemyData.AttackPreparationDuration)
        {
            return false;
        }

        if (!isAligned)
        {
            // 速度0は回転停止の設定なので、永久に予備動作で待機せず今回の射撃を見送る。
            if (rotationSpeedDegreesPerSecond <= 0f)
            {
                isPreparationActive = false;
                return true;
            }

            return false;
        }

        // 許容角内に入った実際の砲身の正面を射撃方向として保存する。
        // BeginAttackでPlayerの現在位置を再取得すると、固定する向きと弾道がずれる。
        Vector3 barrelForward = turretRotationTarget.rotation *
            Quaternion.Inverse(initialTurretWorldRotation) * Vector3.forward;
        barrelForward.z = 0f;
        if (barrelForward.sqrMagnitude > MINIMUM_AIM_DIRECTION_SQR_MAGNITUDE)
        {
            preparedShotDirection = barrelForward.normalized;
            hasPreparedShotDirection = true;
        }

        isPreparationActive = false;
        return true;
    }

    public void BeginAttack()
    {
        // 1発だけのBurstや発射間隔0ではBeginBurst内で全弾を撃ち終わる。
        // IsBurstActiveではなく攻撃サイクル単位でロックし、再索敵前の追従を防ぐ。
        isAttackDirectionLocked = true;

        if (!hasPreparedShotDirection)
        {
            projectileShooter.HideAim();
            return;
        }

        // Shooterは目標座標から基準方向を求めるため、現在のFirePointから
        // 確定した砲身方向へ1ワールド単位進んだ点を渡す。既存の射撃精度・ブレは維持する。
        projectileShooter.BeginBurst(
            projectileShooter.FirePointPosition + preparedShotDirection,
            enemyData,
            enemyData.AttackPower);

        isShooting = projectileShooter.IsBurstActive;
    }

    public bool UpdateAttack()
    {
        if (!isShooting)
        {
            return true;
        }

        if (!projectileShooter.UpdateBurst())
        {
            return false;
        }

        isShooting = false;
        return true;
    }

    public void HandleCollisionEnter(
        EnemyContactInfo collision)
    {
        // Turret本体の接触ダメージは持たない。
    }

    public void HandleCollisionStay(
        EnemyContactInfo collision)
    {
        // Turret本体の接触ダメージは持たない。
    }

    public void EndAttack()
    {
        projectileShooter.CancelBurst();
        projectileShooter.HideAim();

        ResetRuntimeState();
    }

    /// <summary>
    /// Alert中に砲身をPlayerへ向ける。Attackの予備動作中はUpdatePreparationが
    /// 回転と照準確定を同じ物理更新で行い、連射開始後はEndAttackまで追従しない。
    /// </summary>
    public void UpdateTurretRotation()
    {
        if (isPreparationActive || isAttackDirectionLocked ||
            !canRotateTurret || turretRotationTarget == null ||
            !TryGetCurrentPlayerTargetPosition(out Vector3 targetPosition))
        {
            return;
        }

        RotateTurretTowards(GetLimitedAimDirection(targetPosition));
    }

    private Vector3 GetLimitedAimDirection(Vector3 targetPosition)
    {
        // 実際の発射元であるFirePointを照準の基準に統一する。
        // 砲身ピボットとの位置差や奥行き差で見た目と発射方向がずれることを防ぐ。
        Vector3 planarDirection = targetPosition - projectileShooter.FirePointPosition;
        planarDirection.z = 0f;

        if (planarDirection.sqrMagnitude <= MINIMUM_AIM_DIRECTION_SQR_MAGNITUDE)
        {
            return Vector3.right * lastHorizontalFacingSign;
        }

        // 真上・真下では直前の左右を保ち、上下反転を防ぐ。
        if (Mathf.Abs(planarDirection.x) > MINIMUM_HORIZONTAL_DIRECTION)
        {
            lastHorizontalFacingSign = Mathf.Sign(planarDirection.x);
        }

        float elevationAngle = Mathf.Atan2(
                planarDirection.y,
                Mathf.Abs(planarDirection.x)) *
            Mathf.Rad2Deg;

        elevationAngle = Mathf.Clamp(
            elevationAngle,
            -maximumDownwardAngle,
            maximumUpwardAngle);

        float elevationRadians = elevationAngle * Mathf.Deg2Rad;
        return new Vector3(
            lastHorizontalFacingSign * Mathf.Cos(elevationRadians),
            Mathf.Sin(elevationRadians),
            0f);
    }

    private bool RotateTurretTowards(Vector3 aimDirection)
    {
        // Prefabで砲身の見た目をワールド+Zに合わせた初期姿勢を軸補正として合成する。
        Quaternion targetRotation =
            Quaternion.LookRotation(aimDirection, Vector3.up) *
            initialTurretWorldRotation;

        turretRotationTarget.rotation = Quaternion.RotateTowards(
            turretRotationTarget.rotation,
            targetRotation,
            Mathf.Max(0f, rotationSpeedDegreesPerSecond) * Time.fixedDeltaTime);

        return Quaternion.Angle(turretRotationTarget.rotation, targetRotation) <=
            AIM_ALIGNMENT_TOLERANCE_DEGREES;
    }

    private void InitializeTurretRotation(Transform visualRoot)
    {
        canRotateTurret = false;

        // Inspector指定を優先し、未指定なら射撃部分foundationを一意に特定する。
        // 土台を含む親Transformを誤って回さない。
        if (turretRotationTarget == null && visualRoot != null)
        {
            turretRotationTarget = FindTurretRotationTarget(visualRoot);
        }

        if (!IsValidTurretRotationTarget(turretRotationTarget, visualRoot))
        {
            Debug.LogWarning(
                $"{nameof(TurretEnemyAttackStrategy)}: Turret Rotation Targetには射撃部分（このモデルではfoundation）を指定してください。" +
                "VisualRoot、土台turret、土台を含む親は回転対象にできません。砲身を正しく向けられないため射撃を見送ります。",
                enemyObject);
            return;
        }

        // この時点で砲身の見た目はワールド+Zを向いている前提。
        // モデル固有のローカル軸補正を初期ワールド回転として保持する。
        // 初期姿勢はXY平面の左右方向を表さないため、真上・真下の場合は右を仮の基準にする。
        initialTurretWorldRotation = turretRotationTarget.rotation;
        lastHorizontalFacingSign = 1f;

        canRotateTurret = true;
    }

    private static bool IsValidTurretRotationTarget(
        Transform candidate,
        Transform visualRoot)
    {
        return visualRoot != null &&
               candidate != null &&
               candidate != visualRoot &&
               candidate.IsChildOf(visualRoot) &&
               !ContainsBaseModel(candidate);
    }

    private static Transform FindTurretRotationTarget(Transform visualRoot)
    {
        Transform result = null;
        Transform[] descendants = visualRoot.GetComponentsInChildren<Transform>(true);

        foreach (Transform candidate in descendants)
        {
            if (candidate == visualRoot ||
                !string.Equals(
                    candidate.name,
                    SHOOTING_MODEL_NAME,
                    StringComparison.OrdinalIgnoreCase) ||
                !IsValidTurretRotationTarget(candidate, visualRoot))
            {
                continue;
            }

            // 複数候補がある場合は、誤った部位を動かさないため自動選択しない。
            if (result != null)
            {
                return null;
            }

            result = candidate;
        }

        return result;
    }

    private static bool ContainsBaseModel(Transform rotationTarget)
    {
        // このPrefabでは名前turretが固定土台。自分自身も含めて検証する。
        // 土台を含む親を回転させると、射撃部分以外まで一緒に動く。
        foreach (Transform child in rotationTarget.GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(
                    child.name,
                    BASE_MODEL_NAME,
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private Vector3 GetPreparationTargetPosition()
    {
        if (TryGetCurrentPlayerTargetPosition(out Vector3 targetWorldPosition))
        {
            return targetWorldPosition;
        }

        // AimTarget未取得時は従来の水平射撃を維持するが、砲身もその方向に合わせる。
        return projectileShooter.FirePointPosition + Vector3.right * fallbackDirectionSign;
    }

    /// <summary>
    /// Player側で指定したAimTargetのワールド座標を取得する。
    /// 未設定時は足元などの別位置へ照準を戻さない。
    /// </summary>
    private bool TryGetCurrentPlayerTargetPosition(
        out Vector3 targetWorldPosition)
    {
        if (!playerReference.TryGetPlayerAimTargetTransform(
                out Transform aimTargetTransform))
        {
            targetWorldPosition = default;
            return false;
        }

        targetWorldPosition = aimTargetTransform.position;
        return true;
    }

    internal void ResetAimForActivity()
    {
        projectileShooter.CancelBurst();
        projectileShooter.HideAim();
        ResetRuntimeState();
        if (canRotateTurret && turretRotationTarget != null)
        {
            turretRotationTarget.rotation = initialTurretWorldRotation;
            lastHorizontalFacingSign = 1f;
        }
    }

    private void ResetRuntimeState()
    {
        isPreparationActive = false;
        isShooting = false;
        hasPreparedShotDirection = false;
        isAttackDirectionLocked = false;

        preparationElapsedTime = 0f;
        fallbackDirectionSign = 1f;
        preparedShotDirection = default;
    }
}
