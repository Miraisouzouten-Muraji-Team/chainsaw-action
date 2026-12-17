using UnityEngine;

[CreateAssetMenu(menuName = "Player/PlayerParameter")]
public class PlayerParameter : ScriptableObject
{
    [Header("プレイヤーの基本パラメータ")]
    // 基本は移動速度/ジャンプ力/重力加速度/落下速度上限
    [Tooltip("移動速度")]
    [SerializeField]
    public float moveSpeed = 5f;
    [Tooltip("横入力がデッドゾーンを超えた直後の目標速度です。0にすると倒し具合に比例します。移動速度を超える値は移動速度に制限します。")]
    [SerializeField, Min(0f)]
    public float minimumMoveSpeed = 4f;
    [Tooltip("加速度")]
    [SerializeField]
    public float acceleration = 10f;
    [Tooltip("減速度")]
    [SerializeField]
    public float deceleration = 10f;

    [Header("攻撃中の移動")]
    // 通常の横移動と地上攻撃の踏み込みに適用する倍率。
    [Tooltip("攻撃中の横移動速度の倍率です。1で通常時と同じ、0.5で半分、0で停止します。地上攻撃の踏み込みと空中攻撃の横移動にも適用します。重力・食い込み・押し戻し・壁ジャンプの速度維持には適用しません。")]
    [SerializeField, Range(0f, 1f)]
    public float attackMoveSpeedMultiplier = 1f;

    [Header("移動スティックの遊び")]
    [Tooltip("横方向の移動入力を無視する範囲です。0.2なら左右とも入力の大きさが0.2以下では移動入力として扱いません。範囲を超えると最低移動速度から、倒し具合に応じて移動速度まで変化します。")]
    [SerializeField, Range(0f, 0.95f)]
    public float moveDeadZone = 0.2f;

    [Header("ジャンプ・重力")]
    [Tooltip("地上から数えたジャンプの最大回数です。2で通常ジャンプと空中ジャンプが各1回です。")]
    [Min(2)] public int maxJumpCount = 2;
    [Tooltip("ジャンプ力")]
    [SerializeField]
    public float jumpForce = 10f;
    [Tooltip("二段ジャンプ力")]
    [SerializeField]
    public float airJumpForce = 10f;
    [Tooltip("コヨーテタイム")]
    [SerializeField, Min(0f)]
    public float coyoteTime = 0.1f;
    [Tooltip("接地中と空中で共通の重力倍率です。上昇と落下は下の項目で個別に調整できます。")]
    [SerializeField]
    public float gravityScale = 1f;
    [Tooltip("空中で上に向かっている間の重力倍率です。1で従来と同じ、下げると上昇が長くなります。")]
    [SerializeField, Min(0f)]
    public float airAscentGravityMultiplier = 1f;
    [Tooltip("ジャンプの頂点から落下する間や、足場から落ちるときの重力倍率です。1で従来と同じ、上げると落下の加速が強くなります。")]
    [SerializeField, Min(0f)]
    public float airDescentGravityMultiplier = 1f;
    [Tooltip("ジャンプ直後の重力倍率")]
    [SerializeField, Range(0.1f, 1f)]
    public float jumpStartGravityMultiplier = 0.5f;
    [Tooltip("落下中の最大重力倍率")]
    [SerializeField, Min(1f)]
    public float maxFallGravityMultiplier = 2f;
    [Tooltip("落下開始からの最大重力までの時間")]
    [SerializeField, Min(0.01f)]
    public float fallGravityIncreaseTime = 0.5f;
    [Tooltip("落下速度上限")]
    [SerializeField, Min(0.1f)]
    public float maxFallSpeed = 20f;

    [Header("ジャンプの跳び出し・長押し")]
    [Tooltip("通常ジャンプの初速に追加する上向きの力積です。質量が大きいほど追加速度は小さくなります。0で追加なし。")]
    [SerializeField, Min(0f)] public float jumpLaunchImpulse = 5f;
    [Tooltip("二段ジャンプの初速に追加する上向きの力積です。0で追加なし。")]
    [SerializeField, Min(0f)] public float airJumpLaunchImpulse = 5f;
    [Tooltip("長押しによる上昇補助を行う最大秒数です。")]
    [SerializeField, Min(0f)] public float jumpHoldMaxSeconds = 0.2f;
    [Tooltip("長押し補助中の上昇重力倍率です。小さいほど上へ伸びます。")]
    [SerializeField, Range(0.05f, 1f)] public float jumpHoldGravityScale = 0.6f;
    [Tooltip("上昇中にボタンを離した瞬間に残す上下速度の割合です。小さいほど短押しで低く跳びます。")]
    [SerializeField, Range(0f, 1f)] public float jumpReleaseSpeedRatio = 0.5f;
    [Tooltip("通常・二段ジャンプ後の落下重力倍率です。1より小さいと落下加速が緩やかになります。")]
    [SerializeField, Range(0.05f, 1f)] public float jumpFallGravityScale = 0.75f;

    [Header("ジャンプ頂点")]
    [Tooltip("ジャンプ頂点付近で使用する重力倍率")]
    [SerializeField, Min(0f)]
    public float jumpApexGravityMultiplier = 0.4f;
    [Tooltip("ジャンプ頂点付近で使用する重力倍率(落下時)")]
    [SerializeField, Min(0f)]
    public float jumpApexGravityMultiplierFall = 0.9f;

    [Header("ジャンプの天井接触：落下までの猶予")]
    // 猶予の設定だけを管理する。残り時間や接触状態はController側で管理する。
    [Tooltip("通常ジャンプ・二段ジャンプ・壁ジャンプで天井に当たったとき、残っている上昇の勢いがなくなるまで落下を待ちます。")]
    [SerializeField] public bool enableCeilingFallGrace = true;
    [Tooltip("天井に当たってから落下を待つ最大秒数です。0なら無効です。実際の猶予は衝突直前の上昇速度とジャンプ重力で短くなります。通常・二段ジャンプでは衝突前までの長押し設定が上昇速度に反映されます。")]
    [SerializeField, Min(0f)] public float ceilingFallGraceMaxSeconds = 0.25f;

    [Header("ジャンプ：3本Ray接地判定")]
    [Tooltip("接地を判定する地形レイヤー。Nothingなら食い込み衝突判定の地形レイヤーを使用します。")]
    public LayerMask groundRayLayers;
    [Tooltip("足元中央のTransformから、前と後ろのRayを横方向にずらす距離です。")]
    [Min(0f)] public float groundRaySideOffset = 0.35f;
    [Tooltip("Ground Check Transformの位置からRayの開始位置を上へずらす距離です。")]
    [Min(0.01f)] public float groundRayStartHeight = 0.1f;
    [Tooltip("足元から下向きに地面を探すRayの長さ。開始位置からの距離です。")]
    [Min(0.01f)] public float groundRayDistance = 0.25f;
    [Tooltip("床として認める面の法線Yの下限です。0.7で約45.6度、0.5で60度まで。Controller・壁停止・食い込みで共通使用します。")]
    [Range(0.1f, 1f)] public float groundRayNormalThreshold = 0.7f;
    [Tooltip("Rayが床を検出した際、足元から床までの距離がこの値以下なら接地確定します。Rayの探索距離とは別の値です。")]
    [Min(0f)] public float groundRayContactTolerance = 0.03f;

    [Header("斜面への追従")]
    [Tooltip("接地直後の短い下り追従距離です。本体の形状で下方向を調べます。大きすぎると小さな段差を降りても接地を維持します。")]
    [Min(0f)] public float slopeGroundSnapDistance = 0.1f;
    [Tooltip("通常歩行中に斜面へ押し付ける速度です。食い込み中の押し付けとは別です。")]
    [Min(0f)] public float slopeGroundStickSpeed = 1f;
    [Tooltip("本体形状で前方の坂を先読みする最大距離です。実際には1物理更新分の移動距離と小さな余白までに制限します。")]
    [Min(0f)] public float slopeGroundProbeDistance = 0.2f;

    [Header("壁衝突時のパラメータ")]
    // 壁衝突時のパラメータ
    [Tooltip("ノックバックスピード")]
    [SerializeField, Min(0f)]
    public float wallKnockbackSpeed = 5f;
    [Tooltip("ノックバックでの減速")]
    [SerializeField, Min(0.01f)]
    public float wallKnockbackDeceleration = 10f;
    [Tooltip("ノックバックでの上昇数")]
    [SerializeField, Min(0f)]
    public float wallKnockbackUpwardForce = 5f;
    [Tooltip("強衝突が発生したときの硬直時間")]
    [SerializeField, Min(0.01f)]
    public float diggingImpactStunDuration = 0.2f;
    [Tooltip("強衝突時に発生するカメラシェイクの時間")]
    [SerializeField, Min(0f)]
    public float impactShakeDuration = 0.15f;
    [Tooltip("強衝突時のカメラシェイクの強さ")]
    [SerializeField, Min(0f)]
    public float impactShakeMagnitude = 0.1f;

    [Header("食い込みパラメータ")]
    // 食い込み速度/硬直とカメラシェイク
    [Tooltip("食い込み速度")]
    [SerializeField, Min(0f)]
    public float surfaceStickSpeed = 5f;
    [Tooltip("壁に食い込んでいるときの上昇速度")]
    [SerializeField, Min(0f)]
    public float wallClimbSpeed = 5f;
    [Tooltip("壁へ直接食い込んだとき、回転速度をこの値で割って壁登りの基本速度へ加えます。小さいほど加速が大きくなります。床から壁へ移るときの速度引き継ぎには使用しません。")]
    [SerializeField, Min(0.01f)]
    public float directWallSpeedDivisor = 100f;
    [Tooltip("食い込み壁ジャンプ力")]
    [SerializeField, Min(0f)]
    public float surfaceStickJumpForce = 10f;
    [Tooltip("壁ジャンプの角度")]
    [SerializeField, Range(0f, 90f)]
    public float surfaceStickJumpAngle = 45f;
    [Tooltip("壁ジャンプ時の硬直時間")]
    [SerializeField, Min(0f)]
    public float surfaceStickJumpStunTime = 0.1f;
    [Tooltip("壁ジャンプ時のカメラシェイク")]
    [SerializeField, Min(0f)]
    public float surfaceStickJumpCameraShake = 0.1f;
    [Tooltip("壁ジャンプ後の速度上書きしない時間")]
    [SerializeField, Min(0f)]
    public float surfaceStickJumpNoOverrideTime = 0.1f;
    [Tooltip("衝突速度")]
    [SerializeField, Min(0f)]
    public float surfaceStickCollisionSpeed = 5f;

    [Header("敵食い込み解除の加速")]
    [Tooltip("敵から飛び出すときの初速です。左スティックを倒した方向へ、どの向きでも同じ速さで飛び出します。")]
    [SerializeField, Min(0f)]
    public float enemyDiggingJumpSpeed = 18f;

    [Tooltip("敵から飛び出したときの勢いを弱める秒数です。横方向は、残りの勢いと移動入力に応じて途中で空中操作に切り替わります。0なら飛び出し専用の速度を最初の物理フレームにだけ適用します。")]
    [SerializeField, Min(0f)]
    public float enemyReleaseEaseDuration = 0.4f;

    [Tooltip("敵食い込みジャンプで、飛び出す方向のステージとの干渉を調べる距離です。1物理フレームの移動距離より短い場合は、その移動距離を使用します。")]
    [SerializeField, Min(0f)]
    public float enemyDiggingJumpProbeDistance = 1f;

    [Header("角のパラメータ")]
    // 天井の角の処理値
    [Tooltip("角の許容範囲")]
    [SerializeField, Min(0.01f)]
    public float cornerTolerance = 0.1f;
    [Tooltip("角の押し出し速度")]
    [SerializeField, Min(0.1f)]
    public float cornerPushSpeed = 5f;
    [Tooltip("角でのジャンプ力")]
    [SerializeField, Min(0f)]
    public float cornerJumpForce = 10f;
    [Tooltip("天井や壁を判定する接触面の法線の閾値")]
    [SerializeField, Range(0.1f, 0.95f)]
    public float impactSurfaceNormalThreshold = 0.7f;
    [Header("コンボ設定")]
    [Tooltip("アニメーション間隔変更")]
    [SerializeField, Range(0.1f, 1f)]
    public float comboAdvanceTime = 1;

    [Header("プレイヤーの移動・食い込みの追加調整")]
    [Tooltip("食い込みを解除した後に速度を残すカーブです。横軸は解除後の秒数、縦軸は残す割合（0～1）です。最後のキーの時刻まで慣性を適用します。例：0秒で1、0.6秒で0。キーを削除すると無効になります。")]
    public AnimationCurve diggingReleaseMomentumCurve =
        AnimationCurve.Linear(0f, 1f, 0.6f, 0f);

    [Tooltip("上り坂から食い込みを解除して飛び出すときの速度倍率です。坂に沿った角度のまま、飛ぶ距離を調整します。1で追加加速なし。")]
    [Min(1f)]
    public float uphillDiggingReleaseSpeedMultiplier = 1.5f;

    [Tooltip("足元から何メートル上まで壁上端の床を探すかを指定します。0にすると乗り越え補助を無効にします。")]
    [Min(0f)]
    public float wallTopMaxRise = 0.85f;

    [Tooltip("壁の上端を越える横移動と、上昇が足りないときの補助に使う速度です。登ってきた上向きの勢いが強い場合はその速度を優先します。")]
    [Min(0.1f)]
    public float wallTopMoveSpeed = 8f;

    [Tooltip("通常の移動食い込みで敵に接触して被弾した直後の移動速度倍率です。1で減速なし。")]
    [Range(0f, 1f)]
    public float diggingContactSpeedMultiplier = 0.8f;

    [Tooltip("接触被弾後、元の食い込み速度へ戻るまでの秒数です。0で減速なし。")]
    [Min(0f)]
    public float diggingContactRecoverySeconds = 0.2f;

    [Tooltip("天井に食い込んだ状態でジャンプしたとき、天井から下へ離れる初速です。斜め天井の継ぎ目へ上向きに押し込まないために使用します。")]
    [Min(0.01f)]
    public float ceilingJumpReleaseSpeed = 6f;

    [Tooltip("天井ジャンプ後、下向きの離脱を保証する秒数です。この間は天井角の持ち上げ補正と再食い込みを停止します。")]
    [Min(0.01f)]
    public float ceilingJumpReleaseDuration = 0.12f;

    [Tooltip("NothingならDetectorのTerrain Layersを使用。指定する場合は敵を含めない")]
    public LayerMask impactTerrainLayers;

    [Header("移動と攻撃のエフェクト")]
    [Tooltip("歩行アニメーションを再生するAnimatorのレイヤー番号です。通常の基本レイヤーは0です。")]
    [Min(0)]
    public int walkEffectAnimatorLayer;

    [Tooltip("歩行エフェクトを生成する間隔です。小さいほど密に出ます。")]
    [Min(0.02f)]
    public float walkEffectInterval = 0.15f;

    [Tooltip("ブレンド中の歩行クリップを再生中とみなす最小の重みです。")]
    [Range(0.01f, 1f)]
    public float walkEffectMinimumWeight = 0.1f;

    [Tooltip("着地エフェクトに必要な空中時間です。斜面の接地判定が短く途切れたときの連発を防ぎます。")]
    [Min(0f)]
    public float landingEffectMinimumAirSeconds = 0.08f;

    [Tooltip("攻撃エフェクトの斬撃が最後まで進む秒数です。食い込みで止まっている時間は含みません。")]
    [Min(0.01f)]
    public float slashEffectDuration = 0.25f;

    [Tooltip("歩行エフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float walkEffectLifetime = 2f;

    [Tooltip("通常ジャンプエフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float jumpEffectLifetime = 2f;

    [Tooltip("二段ジャンプエフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float doubleJumpEffectLifetime = 2f;

    [Tooltip("着地エフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float landingEffectLifetime = 2f;

    [Tooltip("地上弱攻撃開始エフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float groundAttackEffectLifetime = 2f;

    [Tooltip("空中弱攻撃開始エフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float airAttackEffectLifetime = 2f;

    [Tooltip("地上の振り抜きエフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float groundSwingEffectLifetime = 2f;

    [Tooltip("空中の振り抜きエフェクトを生成してから削除するまでの秒数です。")]
    [Min(0.01f)] public float airSwingEffectLifetime = 2f;

    [Header("接触判定と移動の細かい調整")]
    [Tooltip("天井接触後に落下猶予を開始するために必要な上昇速度です。")]
    [Min(0f)] public float ceilingGraceMinimumUpwardSpeed = 0.05f;

    [Tooltip("坂の端で直前の上り坂の傾きを使える時間です。")]
    [Min(0f)] public float uphillDiggingSlopeMemorySeconds = 0.08f;

    [Tooltip("壁上端で本体が地形に当たらないように確保する距離です。")]
    [Min(0f)] public float wallTopClearance = 0.06f;

    [Tooltip("壁の乗り越え完了とみなす残り距離です。")]
    [Min(0f)] public float wallTopPositionTolerance = 0.012f;

    [Tooltip("壁の乗り越え先に障害物がないか確認する追加距離です。")]
    [Min(0f)] public float wallTopStepMargin = 0.005f;

    [Tooltip("壁上端から奥に向かって床を探す照会回数です。")]
    [Min(1)] public int wallTopProbeCount = 4;

    [Tooltip("壁上端の床を探すときの照会間隔です。")]
    [Min(0f)] public float wallTopProbeSpacing = 0.12f;

    [Tooltip("敵から飛び出して逆方向へ入力したとき、横の勢いを抑える速さを決める秒数です。")]
    [Min(0.001f)] public float enemyReleaseTurnBrakeTime = 0.08f;

    [Tooltip("壁を登れない状態が何秒続けば診断ログを出すかを指定します。")]
    [Min(0f)] public float wallStallSeconds = 0.3f;

    [Tooltip("壁登りで正常とみなす実測速度と指示速度の比率です。")]
    [Range(0f, 1f)] public float wallProgressRatio = 0.1f;

    [Tooltip("平地とみなす床の法線Yの下限です。1に近いほど平地として扱う傾きが小さくなります。")]
    [Range(0.9f, 1f)] public float flatGroundNormalY = 0.999f;

    [Tooltip("床や天井の角補正を行うために必要な最小の重なりです。")]
    [Min(0f)] public float minimumCornerOverlap = 0.02f;

    [Tooltip("角補正で地形と離すために足す距離です。")]
    [Min(0f)] public float cornerCorrectionExtraMargin = 0.005f;

    [Tooltip("ジャンプや反動の直後に床の再接地を無視する時間です。")]
    [Min(0f)] public float launchGroundIgnoreSeconds = 0.1f;

    [Tooltip("天井の角補正直後に強衝突を抑える時間です。")]
    [Min(0f)] public float ceilingCornerGraceSeconds = 0.12f;

    [Tooltip("天井食い込み時の衝突前速度を保存する長さを、物理更新の回数で指定します。")]
    [Min(0f)] public float ceilingImpactVelocityMemorySteps = 1.5f;
}
