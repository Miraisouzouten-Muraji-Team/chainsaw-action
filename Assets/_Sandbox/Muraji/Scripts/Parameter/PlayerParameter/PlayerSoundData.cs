using UnityEngine;
using UnityEngine.Serialization;

[CreateAssetMenu(fileName = "PlayerSoundData", menuName = "Player/Player Sound Data")]
public sealed class PlayerSoundData : ScriptableObject
{
    internal const float DEFAULT_TRANSITION_FADE_OUT_SECONDS = 0.35f;
    internal const float DEFAULT_BATTLE_AREA_FADE_IN_SECONDS = 0.3f;

    [System.Serializable]
    public struct Cue
    {
        [Tooltip("再生する音声クリップです。空欄時に既定音を使う項目は、親の設定欄に記載しています。")]
        [SerializeField] private AudioClip clip;
        [Tooltip("この音だけの音量です。ゲーム全体のSE音量はミキサーで調整します。")]
        [SerializeField, Range(0f, 1f)] private float volume;

        public AudioClip Clip => clip;
        public float Volume => volume;

        // クリップ未設定時の初期音量を指定する。
        public Cue(float volume)
        {
            clip = null;
            this.volume = volume;
        }
    }

    [Header("移動・ジャンプ")]
    [Tooltip("SE_Player_Footstep。地面の上で移動している間、一定間隔で鳴らす足音です。")]
    [SerializeField] private Cue walk = new(1f);
    [Tooltip("足音と次の足音の間隔です。単発の足音クリップを指定してください。")]
    [SerializeField, Min(0.02f)] private float walkInterval = 0.3f;
    [Tooltip("SE_Player_Jump。通常ジャンプと壁ジャンプの踏み切りで鳴らす音です。")]
    [SerializeField] private Cue jump = new(1f);
    [Tooltip("SE_Player_DoubleJump。二段ジャンプと天井からの離脱で鳴らす音です。")]
    [SerializeField] private Cue doubleJump = new(1f);

    [Header("チェーンソーエンジン")]
    [Tooltip("SE_Player_Idle。低アクセル時を中心に流すアイドル音です。ループ用の素材を指定してください。")]
    [SerializeField] private Cue idleEngine = new(1f);
    [Tooltip("アクセルが上がるほど強く流す高回転音です。ループ用の素材を指定してください。")]
    [SerializeField] private Cue revEngine = new(1f);
    [Tooltip("アクセルが最も低いときのエンジン音の高さです。1で素材そのままの高さです。")]
    [SerializeField, Range(0.1f, 3f)] private float idleEnginePitch = 1f;
    [Tooltip("アクセルが最大のときのエンジン音の高さです。")]
    [SerializeField, Range(0.1f, 3f)] private float maxEnginePitch = 1.6f;

    [Header("攻撃・被弾・衝突")]
    [Tooltip("SE_Player_LightAttackHit1。地上・空中の弱攻撃で、敵への食い込みダメージが入るたびに鳴らす単発音です。")]
    [FormerlySerializedAs("weakAttack")]
    [SerializeField] private Cue weakAttackDiggingHit = new(1f);
    [Tooltip("SE_Player_LightAttackFinishHit。弱攻撃の最後の振り抜きで、敵にダメージが入ったときに鳴らす単発音です。")]
    [SerializeField] private Cue weakAttackFinisher = new(1f);
    [Tooltip("インパクトフレームの最初のコマを表示したときに一度だけ鳴らす音です。")]
    [SerializeField] private Cue impactFrameStart = new(1f);
    [Tooltip("SE_Player_Hurt。敵などからのダメージでHPが減ったときに鳴らす音です。")]
    [InspectorName("敵などからの被ダメージ"), SerializeField] private Cue damage = new(1f);
    [Tooltip("敵などからの被弾音が重ならないようにする、最短の再生間隔です。")]
    [SerializeField, Min(0f)] private float damageInterval = 0.18f;
    [Tooltip("ダメージ床でHPが実際に減ったときのプレイヤー被弾音です。")]
    [InspectorName("ダメージ床からの被ダメージ"), SerializeField] private Cue floorDamage = new(0.7f);
    [Tooltip("床に乗り続けた場合、この秒数が経過するまで被弾音を鳴らしません。")]
    [SerializeField, Min(0f)] private float floorDamageInterval = 0.3f;
    [Tooltip("食い込み中に壁や天井へ強く衝突して、硬直が始まったときに鳴らす音です。")]
    [SerializeField] private Cue collision = new(1f);

    [Header("食い込み")]
    [Tooltip("アクセルが最低のときの食い込みループ音の高さです。1で素材そのままの高さです。")]
    [SerializeField, Range(0.1f, 3f)] private float minDiggingPitch = 1f;
    [Tooltip("アクセルが最大のときの食い込みループ音の高さです。最低ピッチより小さい値は、最低ピッチと同じ扱いになります。")]
    [SerializeField, Range(0.1f, 3f)] private float maxDiggingPitch = 1.4f;
    [Tooltip("SE_Player_SurfaceBite_swingdown（登録素材は SE_Player_SurfaceBite_swingup.wav）。床・壁・天井へ刃を振り始めるイベントから、刃先の接触イベントまで流す音です。待機中は鳴りません。")]
    [SerializeField] private Cue terrainDiggingApproach = new(1f);
    [Tooltip("SE_Player_SurfaceBiteStart（登録素材は SE_Player_SurfaceBiteStart.xlsx.wav）。床・壁・天井への食い込みモーションで、既存の姿勢停止イベントと同時に鳴らす単発音です。")]
    [SerializeField] private Cue terrainTipContact = new(1f);
    [Tooltip("床・壁・天井への食い込み時に、接触音と同じタイミングで重ねて鳴らす単発音です。")]
    [SerializeField] private Cue terrainTipContactSecondary = new(1f);
    [Tooltip("SE_Player_SurfaceBiteloop。床・壁・天井への食い込み中と、弱攻撃で敵に食い込んでいる間に流すループ音です。")]
    [SerializeField] private Cue terrainDigging = new(1f);
    [Tooltip("SE_Player_EnemyBiteStart。通常の敵食い込みが始まったときに一度だけ鳴らす音です。")]
    [SerializeField] private Cue enemyDiggingStart = new(1f);
    [Tooltip("SE_Player_EnemyBiteLoop。通常の敵食い込みの開始時に開始音と同時に再生し、接続中に流し続けるループ音です。")]
    [SerializeField] private Cue enemyDigging = new(1f);

    [Header("移動・衝突")]
    [Tooltip("SE_Player_Land。")]
    [SerializeField] private Cue land = new(1f);
    [Tooltip("SE_Player_WallKick。")]
    [SerializeField] private Cue wallKick = new(1f);
    [Tooltip("SE_Player_FloorBiteWallCrash。")]
    [SerializeField] private Cue floorBiteWallCrash = new(1f);
    [Tooltip("SE_Player_WallTopCeilingHit。")]
    [SerializeField] private Cue wallTopCeilingHit = new(1f);

    [Header("食い込みの追加レイヤー・解除")]
    [Tooltip("SE_Player_FloorBiteLoop。床で共通チェーンソー音に重ねるループ。")]
    [SerializeField] private Cue floorBiteLoop = new(1f);
    [Tooltip("SE_Player_WallBiteLoop。壁で共通チェーンソー音に重ねるループ。")]
    [SerializeField] private Cue wallBiteLoop = new(1f);
    [Tooltip("SE_Player_CeilingBiteLoop。天井で共通チェーンソー音に重ねるループ。")]
    [SerializeField] private Cue ceilingBiteLoop = new(1f);
    [Tooltip("SE_Player_EnemyBite_swingdown。")]
    [SerializeField] private Cue enemyBiteSwing = new(1f);
    [Tooltip("SE_Player_BiteRelease。")]
    [SerializeField] private Cue biteRelease = new(1f);
    [Tooltip("食い込み終了後にループ音が消えるまでの秒数です。0にするとすぐ停止します。")]
    [SerializeField, Min(0f)] private float biteReleaseFadeSeconds = 0.2f;
    [Tooltip("ボーナス食い込み中だけループするSEです。")]
    [SerializeField] private Cue biteBonus = new(1f);
    [Tooltip("ボーナス食い込みが発動した瞬間に一度だけ再生するSEです。")]
    [SerializeField] private Cue biteBonusStart = new(1f);
    [Tooltip("ボーナス食い込みの条件が外れた直後に減衰を始め、ここで指定した秒数で無音にします。0ならすぐ停止します。")]
    [SerializeField, Min(0f)] private float biteBonusFadeOutSeconds = 0.08f;

    [Header("弱攻撃の振り・連続命中")]
    [Tooltip("SE_Player_LightAttackSwing。")]
    [SerializeField] private Cue lightAttackSwing = new(1f);
    [Tooltip("SE_Player_LightAttackHit2。弱攻撃の食い込みが実際に命中するたび、設定した素材を順番に再生します。")]
    [SerializeField] private Cue weakAttackDiggingHit2 = new(1f);
    [Tooltip("SE_Player_LightAttackHit3。弱攻撃の食い込みが実際に命中するたび、設定した素材を順番に再生します。")]
    [SerializeField] private Cue weakAttackDiggingHit3 = new(1f);
    [Tooltip("SE_Player_LightAttackHit4。弱攻撃の食い込みが実際に命中するたび、設定した素材を順番に再生します。")]
    [SerializeField] private Cue weakAttackDiggingHit4 = new(1f);

    [Header("通常の敵食い込み・与ダメージループ")]
    [Tooltip("SE_Player_Enemydamage1。通常の敵食い込みで最初のダメージから解除まで再生。接続ごとに次の素材を選びます。")]
    [SerializeField] private Cue enemyDamage1 = new(1f);
    [Tooltip("SE_Player_Enemydamage2。通常の敵食い込みで最初のダメージから解除まで再生。接続ごとに次の素材を選びます。")]
    [SerializeField] private Cue enemyDamage2 = new(1f);
    [Tooltip("SE_Player_Enemydamage3。通常の敵食い込みで最初のダメージから解除まで再生。接続ごとに次の素材を選びます。")]
    [SerializeField] private Cue enemyDamage3 = new(1f);
    [Tooltip("SE_Player_Enemydamage4。通常の敵食い込みで最初のダメージから解除まで再生。接続ごとに次の素材を選びます。")]
    [SerializeField] private Cue enemyDamage4 = new(1f);

    [Header("HP・復帰")]
    [Tooltip("SE_Player_LowHP。HPが設定した割合以下になったときに一度再生。")]
    [SerializeField] private Cue lowHP = new(1f);
    [Tooltip("SE_Player_AutoHealStart。")]
    [SerializeField] private Cue autoHealStart = new(1f);
    [Tooltip("SE_Player_Death。")]
    [SerializeField] private Cue death = new(1f);
    [Tooltip("SE_Player_Respawn。")]
    [SerializeField] private Cue respawn = new(1f);

    [Tooltip("残りHPがこの割合以下に下がった瞬間に警告音を一度鳴らします。")]
    [SerializeField, Range(0f, 1f)] private float lowHealthRatio = 0.2f;
    public float LowHealthRatio => lowHealthRatio;

    [Header("場面切り替え")]
    [Tooltip("バトルエリアの扉演出やゴール時に、再生中のプレイヤーSEが消えるまでの実時間です。ゴールでは画面が暗くなるまでの時間が上限です。0ならすぐ止めます。")]
    [SerializeField, Min(0f)] private float transitionFadeOutSeconds = DEFAULT_TRANSITION_FADE_OUT_SECONDS;

    [Tooltip("バトルエリアの扉演出が終わってから、プレイヤーSEが元の音量に戻るまでの実時間です。0ならすぐ戻します。")]
    [SerializeField, Min(0f)] private float battleAreaFadeInSeconds = DEFAULT_BATTLE_AREA_FADE_IN_SECONDS;

    public float TransitionFadeOutSeconds => Mathf.Max(0f, transitionFadeOutSeconds);
    public float BattleAreaFadeInSeconds => Mathf.Max(0f, battleAreaFadeInSeconds);

    public Cue Land => land;
    public Cue WallKick => wallKick;
    public Cue FloorBiteWallCrash => floorBiteWallCrash;
    public Cue WallTopCeilingHit => wallTopCeilingHit;
    public Cue FloorBiteLoop => floorBiteLoop;
    public Cue WallBiteLoop => wallBiteLoop;
    public Cue CeilingBiteLoop => ceilingBiteLoop;
    public Cue EnemyBiteSwing => enemyBiteSwing;
    public Cue BiteRelease => biteRelease;
    public float BiteReleaseFadeSeconds => Mathf.Max(0f, biteReleaseFadeSeconds);
    public Cue BiteBonus => biteBonus;
    public Cue BiteBonusStart => biteBonusStart;
    public float BiteBonusFadeOutSeconds => Mathf.Max(0f, biteBonusFadeOutSeconds);
    public Cue LightAttackSwing => lightAttackSwing;
    public Cue LowHP => lowHP;
    public Cue AutoHealStart => autoHealStart;
    public Cue Death => death;
    public Cue Respawn => respawn;

    internal Cue NextWeakHit(ref int index)
    {
        for (int i = 0; i < 4; i++)
        {
            Cue cue = index switch
            {
                0 => weakAttackDiggingHit,
                1 => weakAttackDiggingHit2,
                2 => weakAttackDiggingHit3,
                _ => weakAttackDiggingHit4,
            };
            index = (index + 1) % 4;
            if (cue.Clip != null && cue.Volume > 0f) return cue;
        }
        return default;
    }

    internal Cue NextEnemyDamageLoop(ref int index)
    {
        for (int i = 0; i < 4; i++)
        {
            Cue cue = index switch
            {
                0 => enemyDamage1,
                1 => enemyDamage2,
                2 => enemyDamage3,
                _ => enemyDamage4,
            };
            index = (index + 1) % 4;
            if (cue.Clip != null && cue.Volume > 0f) return cue;
        }
        return default;
    }

    public Cue Walk => walk;
    public float WalkInterval => Mathf.Max(0.02f, walkInterval);
    public Cue Jump => jump;
    public Cue DoubleJump => doubleJump;
    public Cue IdleEngine => idleEngine;
    public Cue RevEngine => revEngine;
    public float IdleEnginePitch => idleEnginePitch;
    public float MaxEnginePitch => maxEnginePitch;

    // 正規化されたアクセル値から、接続中のループ音に共通するピッチを求める。
    internal float EvaluateDiggingPitch(float power)
    {
        return Mathf.Lerp(minDiggingPitch, Mathf.Max(minDiggingPitch, maxDiggingPitch), power);
    }
    public Cue WeakAttackDiggingHit => weakAttackDiggingHit;
    public Cue WeakAttackFinisher => weakAttackFinisher;
    public Cue ImpactFrameStart => impactFrameStart;
    public Cue Damage => damage;
    public float DamageInterval => Mathf.Max(0f, damageInterval);
    public Cue FloorDamage => floorDamage;
    public float FloorDamageInterval => Mathf.Max(0f, floorDamageInterval);
    public Cue Collision => collision;
    public Cue TerrainDiggingApproach => terrainDiggingApproach;
    public Cue TerrainTipContact => terrainTipContact;
    public Cue TerrainTipContactSecondary => terrainTipContactSecondary;
    public Cue TerrainDigging => terrainDigging;
    public Cue EnemyDiggingStart => enemyDiggingStart;
    public Cue EnemyDigging => enemyDigging;
}
