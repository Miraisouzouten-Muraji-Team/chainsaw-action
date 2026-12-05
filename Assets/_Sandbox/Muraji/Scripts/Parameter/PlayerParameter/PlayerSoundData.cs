using UnityEngine;
using UnityEngine.Serialization;

[CreateAssetMenu(fileName = "PlayerSoundData", menuName = "Player/Player Sound Data")]
public sealed class PlayerSoundData : ScriptableObject
{
    [System.Serializable]
    public struct Cue
    {
        [Tooltip("再生する音声クリップです。空欄にすると、この音は再生しません。")]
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
    [Tooltip("地面の上で移動している間、一定間隔で鳴らす足音です。")]
    [SerializeField] private Cue walk = new(1f);
    [Tooltip("足音と次の足音の間隔です。単発の足音クリップを指定してください。")]
    [SerializeField, Min(0.02f)] private float walkInterval = 0.3f;
    [Tooltip("通常ジャンプと壁ジャンプの踏み切りで鳴らす音です。")]
    [SerializeField] private Cue jump = new(1f);
    [Tooltip("二段ジャンプと天井からの離脱で鳴らす音です。")]
    [SerializeField] private Cue doubleJump = new(1f);

    [Header("チェーンソーエンジン")]
    [Tooltip("低アクセル時を中心に流すアイドル音です。ループ用の素材を指定してください。")]
    [SerializeField] private Cue idleEngine = new(1f);
    [Tooltip("アクセルが上がるほど強く流す高回転音です。ループ用の素材を指定してください。")]
    [SerializeField] private Cue revEngine = new(1f);
    [Tooltip("アクセルが最も低いときのエンジン音の高さです。1で素材そのままの高さです。")]
    [SerializeField, Range(0.1f, 3f)] private float idleEnginePitch = 1f;
    [Tooltip("アクセルが最大のときのエンジン音の高さです。")]
    [SerializeField, Range(0.1f, 3f)] private float maxEnginePitch = 1.6f;

    [Header("攻撃・被弾・衝突")]
    [Tooltip("地上・空中の弱攻撃で、敵への食い込みダメージが入るたびに鳴らす単発音です。")]
    [FormerlySerializedAs("weakAttack")]
    [SerializeField] private Cue weakAttackDiggingHit = new(1f);
    [Tooltip("弱攻撃の最後の振り抜きで、敵にダメージが入ったときに鳴らす単発音です。")]
    [SerializeField] private Cue weakAttackFinisher = new(1f);
    [Tooltip("実際にHPが減ったときに鳴らす音です。")]
    [SerializeField] private Cue damage = new(1f);
    [Tooltip("ダメージ床などで被ダメ音が重ならないようにする、最短の再生間隔です。")]
    [SerializeField, Min(0f)] private float damageInterval = 0.18f;
    [Tooltip("食い込み中に壁や天井へ強く衝突して、硬直が始まったときに鳴らす音です。")]
    [SerializeField] private Cue collision = new(1f);

    [Header("食い込み")]
    [Tooltip("食い込みモーションの開始から、刃先が床・壁・天井に接触する既存のアニメーションイベントまで流す音です。ループ用の素材を指定してください。")]
    [SerializeField] private Cue terrainDiggingApproach = new(1f);
    [Tooltip("床・壁・天井への食い込みモーションで、既存の姿勢停止イベントと同時に鳴らす単発音です。")]
    [SerializeField] private Cue terrainTipContact = new(1f);
    [Tooltip("床・壁・天井への食い込み時に、接触音と同じタイミングで重ねて鳴らす単発音です。")]
    [SerializeField] private Cue terrainTipContactSecondary = new(1f);
    [Tooltip("床・壁・天井への食い込み中と、弱攻撃で敵に食い込んでいる間に流すループ音です。")]
    [SerializeField] private Cue terrainDigging = new(1f);
    [Tooltip("通常の敵食い込みが始まったときに一度だけ鳴らす音です。")]
    [SerializeField] private Cue enemyDiggingStart = new(1f);
    [Tooltip("通常の敵食い込みの開始時に開始音と同時に再生し、接続中に流し続けるループ音です。")]
    [SerializeField] private Cue enemyDigging = new(1f);

    public Cue Walk => walk;
    public float WalkInterval => Mathf.Max(0.02f, walkInterval);
    public Cue Jump => jump;
    public Cue DoubleJump => doubleJump;
    public Cue IdleEngine => idleEngine;
    public Cue RevEngine => revEngine;
    public float IdleEnginePitch => idleEnginePitch;
    public float MaxEnginePitch => maxEnginePitch;
    public Cue WeakAttackDiggingHit => weakAttackDiggingHit;
    public Cue WeakAttackFinisher => weakAttackFinisher;
    public Cue Damage => damage;
    public float DamageInterval => Mathf.Max(0f, damageInterval);
    public Cue Collision => collision;
    public Cue TerrainDiggingApproach => terrainDiggingApproach;
    public Cue TerrainTipContact => terrainTipContact;
    public Cue TerrainTipContactSecondary => terrainTipContactSecondary;
    public Cue TerrainDigging => terrainDigging;
    public Cue EnemyDiggingStart => enemyDiggingStart;
    public Cue EnemyDigging => enemyDigging;
}
