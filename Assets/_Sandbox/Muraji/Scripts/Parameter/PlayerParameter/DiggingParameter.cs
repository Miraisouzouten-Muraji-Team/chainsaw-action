using UnityEngine;

/// <summary>
/// チェーンソー食い込みの調整値をまとめて管理する設定アセット。
/// プレイヤーごとの進行状態は保持しない。
/// </summary>
[CreateAssetMenu(fileName = "DiggingParameter", menuName = "Player/Digging Parameter")]
public class DiggingParameter : ScriptableObject
{
    [Header("操作と開始ボーナス")]
    [Tooltip("Toggle：押すたび切替／Hold：長押し")]
    public SensorChainsawDigging.InputMode inputMode = SensorChainsawDigging.InputMode.Toggle;

    [Tooltip("食い込みの準備・実行を解除したとき、または弱攻撃が終わったときから、次の食い込み準備まで待つ秒数です。0にすると待ちません。")]
    [Min(0f)]
    public float preparationCooldownSeconds = 0.15f;

    [Tooltip("ボーナスを発動できるアクセル値の割合です。再び食い込むか、一度この割合を下回ってから到達すると再発動できます。")]
    [Range(0f, 1f)]
    public float bonusThreshold = 0.8f;

    [Tooltip("食い込みのボーナス効果が続くゲーム内秒数です。無敵時間は面ごとに設定します。時間切れではアクセル値を減らさず、0でボーナスを無効にします。")]
    [Min(0f)]
    public float bonusActiveSeconds = 3f;

    [Tooltip("食い込みを続けたまま無敵時間が切れたときに、HPダメージを防ぐ追加の秒数です。食い込みを解除すると猶予も終了します。0で猶予を無効にします。")]
    [Min(0f)]
    public float bonusDamageGraceSeconds = 0.15f;

    [Tooltip("弱攻撃の初段で本体が重なったとき、敵の当たり判定とプレイヤーの間に空ける横の距離です。")]
    [Min(0f)]
    public float weakAttackSeparationGap = 0.05f;

    [Header("床")]
    [Tooltip("速度加算＝回転速度÷この値")]
    [Min(0.01f)]
    public float floorSpeedDivisor = 5f;

    [Tooltip("ボーナス時のダッシュ加算速度")]
    [Min(0f)]
    public float floorDashPower = 10f;

    [Tooltip("床食い込み中にボーナスが発動したときの無敵時間です。0で無敵を無効にします。")]
    [Min(0f)]
    public float floorEvadeTime = 0.5f;

    [Header("壁")]
    [Tooltip("回転リソースの消費間隔（秒）")]
    [Min(0.01f)]
    public float wallConsumeInterval = 0.1f;

    [Tooltip("1回あたりの消費量")]
    [Min(0f)]
    public float wallConsumeAmount = 20f;

    [Tooltip("通常の壁ジャンプ速度")]
    [Min(0f)]
    public float wallJumpPower = 10f;

    [Tooltip("ボーナス時の壁ジャンプ速度")]
    [Min(0f)]
    public float bonusWallJumpPower = 15f;

    [Tooltip("壁食い込み中にボーナスが発動したときの無敵時間です。0で無敵を無効にします。")]
    [Min(0f)]
    public float wallEvadeTime = 0.25f;

    [Tooltip("壁を見失っても上昇を続ける時間（秒）")]
    [Min(0f)]
    public float wallContactGraceTime = 2f;

    [Header("天井")]
    [Tooltip("速度加算＝回転速度÷この値")]
    [Min(0.01f)]
    public float ceilingSpeedDivisor = 7.5f;

    [Tooltip("ボーナス時のダッシュ加算速度")]
    [Min(0f)]
    public float ceilingDashPower = 7.5f;

    [Tooltip("天井食い込み中にボーナスが発動したときの無敵時間です。0で無敵を無効にします。")]
    [Min(0f)]
    public float ceilingEvadeTime = 0.35f;

    [Tooltip("天井食い込み中に刃先と天井面が離れても接触とみなす距離です。小さいほど天井端で早く離脱します。")]
    [Min(0f)] public float ceilingTipContactTolerance = 0.05f;

    [Header("壁・天井の刃先")]
    [Tooltip("壁登りと天井移動の姿勢が固定されたときに、刃先を接触面の内側へ入れる深さです。シーンの距離単位で、0なら表面に合わせます。")]
    [Min(0f)] public float wallAndCeilingTipInset = 0.06f;

    [Header("敵：消費は攻撃1回ごと")]
    [Tooltip("敵食い込み中にボーナスが発動したときの無敵時間です。0で無敵を無効にします。")]
    [Min(0f)] public float enemyEvadeTime = 0.5f;

    [Tooltip("床・壁・天井への移動食い込みを開始してから、敵食い込みに派生できる秒数です。0で移動中の敵派生を無効にします。")]
    [Min(0f)] public float movementEnemyDiggingBufferSeconds = 2f;

    [Tooltip("予約済みの敵に接続できる距離の余裕です。中央センサーの中心から当たった場所までを測り、センサーの大きさにこの距離を加えます。")]
    [Min(0f)] public float movementEnemyDiggingBufferExtraReach = 1f;

    [Tooltip("通常の敵食い込みで、最初の刺し位置から刃先をさらに奥へ入れる最大距離です。0なら開始位置のまま追従します。")]
    [Min(0f)] public float enemyTipInsetDistance = 0.22f;

    [Tooltip("通常の敵食い込み姿勢が固定された後、刃先が最大の深さに達するまでの秒数です。0なら姿勢固定後すぐに最大深さを使います。")]
    [Min(0f)] public float enemyTipInsetSeconds = 0.45f;

    [Tooltip("連続攻撃の間隔（秒）")]
    [Min(0.01f)]
    public float enemyAttackInterval = 0.1f;

    [Tooltip("通常の攻撃1回の消費量")]
    [Min(0f)]
    public float enemyConsumeAmount = 1f;

    [Tooltip("ボーナス時の攻撃1回の消費量")]
    [Min(0f)]
    public float bonusEnemyConsumeAmount = 2f;

    [Tooltip("PowerRatioが0のときのダメージ倍率")]
    [Min(0f)]
    public float minDamageMultiplier = 0.9f;

    [Tooltip("PowerRatioが1のときのダメージ倍率")]
    [Min(0f)]
    public float maxDamageMultiplier = 1.25f;

    [Tooltip("ボーナス時に追加で掛ける倍率")]
    [Min(0f)]
    public float bonusDamageMultiplier = 1.5f;

    [Tooltip("敵に食い込み攻撃が命中したときの押し出し力")]
    [Min(0f)]
    public float enemyPushPower = 2f;

    [Header("通常敵食い込みの跳ね返り")]
    [Tooltip("攻撃の消費直前のアクセル値がこの値以下なら、跳ね返り用の命中回数を数えます。")]
    [Min(0f)] public float enemyReboundThreshold = 20f;
    [Tooltip("同じ敵への食い込み中、低アクセルで連続して何回命中すると跳ね返るかを指定します。")]
    [Min(1)] public int enemyReboundHits = 3;
    [Tooltip("跳ね返った瞬間から操作を止める秒数です。硬直中も跳ね返りの移動は続きます。")]
    [Min(0f)] public float enemyReboundStunSeconds = 0.1f;

    [Tooltip("敵から跳ね返された瞬間の横方向の速度です。大きいほど遠くへ押し戻されます。0で横方向の反動をなくします。")]
    [Min(0f)] public float enemyReboundKnockbackSpeed = 4f;

    [Tooltip("敵から跳ね返された瞬間の上方向の速度です。0にすると上向きの初速を加えません。")]
    [Min(0f)] public float enemyReboundUpwardSpeed = 3f;

    [Header("空中入力の接触待ち")]
    [Tooltip("空中で食い込み入力後、最初の接触を待つ最大時間（秒）")]
    [Min(0f)]
    public float airContactWaitDuration = 1f;

    [Header("床から壁への切り替え")]
    [Tooltip("壁を検出する直前に押していれば、壁登りになる猶予時間（秒）")]
    [Min(0f)]
    public float wallClimbInputWindow = 0.2f;

    [Tooltip("床Colliderの切り替え時に一瞬だけ発生するWall判定を無視する時間")]
    [Min(0f)]
    public float floorTransitionWallGraceTime = 0.05f;

    [Header("食い込み解除と接触攻撃")]
    [Tooltip("ホールドで壁食い込みを離してから壁ジャンプを受け付ける秒数です。0にすると無効になります。")]
    [Min(0f)]
    public float wallJumpReleaseBufferSeconds = 0.15f;

    [Tooltip("床・壁・天井への食い込み移動で敵に触れたときの固定ダメージ倍率です。0.3なら食い込み攻撃力の30%。アクセル値とボーナスでは変化しません。")]
    [Range(0f, 1f)]
    public float movementContactDamageMultiplier = 0.3f;

    [Tooltip("地上で弱攻撃後に予約した食い込み入力の接触待ち時間です。長押し中は接触待ちを維持します。")]
    [Min(0f)] public float groundContactWaitAfterAttackSeconds = 0.15f;
}
