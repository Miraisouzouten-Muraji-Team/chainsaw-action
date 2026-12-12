using UnityEngine;

[CreateAssetMenu(menuName = "Player/AttackData")]
public class AttackData : ScriptableObject
{
    [Header("弱攻撃設定")]

    [Tooltip("攻撃力")]
    public int damage;

    [Header("アクセルによるダメージボーナス")]
    [InspectorName("アクセルによるダメージボーナス")]
    [Tooltip("オンなら、命中時のアクセル割合が発動基準以上のときだけダメージを上乗せします。オフならアクセルでダメージは変化しません。")]
    public bool useAcceleratorDamageMultiplier;

    [InspectorName("ボーナス発動アクセル割合（％）")]
    [Tooltip("アクセル最大値に対する発動基準です。80なら最大値の80％以上で発動します。移動や無敵のボーナス条件は変更しません。")]
    [Range(0f, 100f)] public float acceleratorDamageBonusThresholdPercent = 80f;

    [InspectorName("ダメージ上乗せ割合（％）")]
    [Tooltip("ボーナス時に追加するダメージの割合です。50なら1.5倍、100なら2倍になります。最終ダメージは整数に四捨五入します。")]
    [Min(0f)] public float acceleratorDamageBonusPercent = 50f;

    [Tooltip("攻撃ベクトル")]
    public Vector2 attackVector;

    [Tooltip("踏み込み移動量")]
    [Min(0f)]
    public float attackMoveRange;

    [Tooltip("踏み込みの秒数")]
    [Min(0.01f)]
    public float attackMoveDuration = 0.15f;

    [Tooltip("カメラシェイク")]
    [Min(0f)]
    public float cameraShack;

    [Tooltip("ヒットストップ")]
    [Min(0f)]
    public float hitStopTime;

    [Tooltip("空中攻撃での重力設定")]
    [Min(0f)]
    public float airAttackGravityScale = 1.0f;
    [Header("ダメージ数字の表示")]
    [Tooltip("この攻撃が敵のHPを実際に減らしたとき、ダメージ数字を表示します。")]
    public bool showDamagePopup = true;

    [Tooltip("この攻撃の数字の大きさです。1920×1080の画面を基準にした文字サイズです。")]
    [Min(1f)] public float damagePopupFontSize = 56f;

    [InspectorName("ダメージ数字の色（通常）")]
    [Tooltip("アクセルがボーナス発動基準未満のときの文字色です。グラデーションを使う場合は上側の色になります。")]
    public Color damagePopupColor = new Color(0.9f, 1f, 1f, 1f);

    [Header("数字の黒フチ・グラデーション")]
    [Tooltip("オンなら、ネオンの光と別にくっきりしたフチを付けます。画像のような黒フチは、この色を黒にします。")]
    public bool damagePopupUseOutline;

    [Tooltip("くっきりしたフチの色です。黒にすると文字が背景から見分けやすくなります。")]
    public Color damagePopupOutlineColor = Color.black;

    [Tooltip("くっきりしたフチの太さです。最初は0.15〜0.25を試してください。")]
    [Range(0f, 0.5f)] public float damagePopupOutlineWidth = 0.18f;

    [Tooltip("オンなら数字の上側から下側へ色を変化させます。上側と下側の色は命中時のアクセル値で切り替わります。")]
    public bool damagePopupUseGradient;

    [Tooltip("グラデーションを使う場合の、数字の下側の色です。")]
    public Color damagePopupBottomColor = new Color(1f, 0.36f, 0.08f, 1f);

    [Tooltip("数字が出るたびに色合いを少し変える幅です。0なら毎回同じ色、0.02ならわずかな色違いになります。文字の明るさとフチの色は変えません。")]
    [Range(0f, 0.1f)] public float damagePopupHueVariation;

    [Header("数字のネオン")]
    [Tooltip("数字の縁と外側に重ねる光の色です。フォントの字形は変更しません。")]
    public Color damagePopupNeonColor = new Color(0f, 0.9f, 1f, 1f);

    [Tooltip("ネオンの光の濃さです。0なら光だけを消します。くっきりしたフチは別の設定で維持できます。")]
    [Range(0f, 1f)] public float damagePopupNeonStrength = 0.85f;

    [Header("ダメージ数字（ボーナス時）")]
    [InspectorName("ダメージ数字の色（ボーナス）")]
    [Tooltip("アクセルがこの攻撃のボーナス発動基準以上になったときの文字色です。グラデーションを使う場合は上側の色になります。")]
    public Color damagePopupBonusColor = new Color(1f, 0.82f, 0.24f, 1f);

    [InspectorName("アウトラインを使う（ボーナス）")]
    [Tooltip("ボーナス時の数字に、ネオンの光と別にくっきりしたフチを付けます。")]
    public bool damagePopupBonusUseOutline = true;

    [InspectorName("アウトラインの色（ボーナス）")]
    [Tooltip("ボーナス時に表示するフチの色です。アウトラインを使う場合に反映します。")]
    public Color damagePopupBonusOutlineColor = Color.black;

    [InspectorName("アウトラインの太さ（ボーナス）")]
    [Tooltip("ボーナス時に表示するフチの太さです。アウトラインを使う場合に反映します。")]
    [Range(0f, 0.5f)] public float damagePopupBonusOutlineWidth = 0.18f;

    [InspectorName("ボトムカラー（ボーナス）")]
    [Tooltip("グラデーションを使う場合の、ボーナス時の数字の下側の色です。")]
    public Color damagePopupBonusBottomColor = new Color(1f, 0.36f, 0.08f, 1f);

    [InspectorName("ネオンカラー（ボーナス）")]
    [Tooltip("ボーナス時に数字の縁と外側へ重ねる光の色です。光の濃さは通常時と共通です。")]
    public Color damagePopupBonusNeonColor = new Color(1f, 0.65f, 0.14f, 1f);
}
