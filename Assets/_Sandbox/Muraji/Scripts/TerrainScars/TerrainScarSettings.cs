using UnityEngine;

namespace Muraji.TerrainScars
{
    [CreateAssetMenu(menuName = "Muraji/Terrain Scar Settings", fileName = "TerrainScarSettings")]
    public sealed class TerrainScarSettings : ScriptableObject
    {
        [Header("生成と接触判定（ワールド単位）")]
        [Tooltip("移動食い込みの削り跡を表示します。")] public bool showScars = true;
        [Tooltip("削り跡を区切る距離です。短くすると曲面に沿いやすくなります。")]
        [Min(0.02f)] public float spacing = 0.12f;
        [Tooltip("先端が地形に潜れる深さです。壁と天井の刺し込み量より大きくします。")]
        [Min(0.01f)] public float probeDepth = 1.4f;
        [Tooltip("地形から先端が離れても接触とみなす距離です。")]
        [Min(0)] public float tolerance = 0.08f;
        [Tooltip("これを超える一度の移動はワープとして区間を切ります。")]
        [Min(1)] public float teleportDistance = 20f;
        [Tooltip("表面から地形の内側にずらす距離です。")]
        [Min(0)] public float inset = 0.005f;
        [Tooltip("描画位置をワールドの奥行き方向にずらします。")]
        public float zOffset = -0.05f;
        [Tooltip("有効にすると手前の不透明物で隠れます。地形自体に隠れる場合は奥行きを調整します。")]
        public bool useDepthTest;
        [Tooltip("保持する区間数です。満杯になると最も古い跡から再利用します。再生開始時に反映します。")]
        [Range(16, 16000)] public int capacity = 2048;
        [Tooltip("シーンビューに最終接触点と法線、生成した区間を表示します。")]
        public bool debugView;

        [Header("削り溝と焼け跡")]
        [Tooltip("模様の一画素の大きさです。")] [Min(0.005f)] public float pixelSize = 0.025f;
        [Tooltip("最大出力時の溝の太さです。")] [Min(0.01f)] public float width = 0.18f;
        [Tooltip("溝の底の暗さです。地形そのものは変形しません。")] [Range(0,1)] public float depth = 0.8f;
        [Tooltip("削った金属の色です。")] public Color grooveColor = new Color(0.11f,0.085f,0.13f);
        [Tooltip("摩擦で焦げた縁の色です。")] public Color burnColor = new Color(0.32f,0.105f,0.065f);
        [Tooltip("冷却前の発光色です。")] [ColorUsage(false,true)] public Color glowColor = new Color(1,0.21f,0.04f);
        [Tooltip("通常時の最大発光強度です。")] [Min(0)] public float glow = 3f;
        [Tooltip("ひび割れが溝から伸びる長さです。")] [Min(0)] public float crackLength = 0.26f;
        [Tooltip("ひび割れが現れる割合です。")] [Range(0,1)] public float crackDensity = 0.75f;

        [Header("横軸はアクセル値 ÷ 最大値、縦軸は倍率")]
        [Tooltip("溝の太さを変えます。")] public AnimationCurve widthCurve = AnimationCurve.EaseInOut(0,0.24f,1,1);
        [Tooltip("陰影による深さを変えます。")] public AnimationCurve depthCurve = AnimationCurve.Linear(0,0.2f,1,1);
        [Tooltip("焼け跡の濃さを変えます。")] public AnimationCurve burnCurve = AnimationCurve.EaseInOut(0.23f,0,0.85f,1);
        [Tooltip("残留発光の強さを変えます。")] public AnimationCurve glowCurve = AnimationCurve.EaseInOut(0.3f,0,1,1);
        [Tooltip("ひび割れの長さと密度を変えます。")] public AnimationCurve crackCurve = AnimationCurve.EaseInOut(0.58f,0,0.95f,1);

        [Header("ボーナス専用（アクセル低下後も発動中は維持）")]
        [Tooltip("ボーナス時の発光色です。初期値はバリアの色です。")]
        [ColorUsage(false,true)] public Color bonusColor = new Color(0.09803921f,0.8602071f,1f);
        [Tooltip("通常の最大幅に対する倍率です。")] [Min(1)] public float bonusWidth = 1.55f;
        [Tooltip("ボーナス時の発光強度です。")] [Min(0)] public float bonusGlow = 5f;
        [Tooltip("ボーナス時のひび割れの長さ倍率です。")] [Min(0)] public float bonusCracks = 1.6f;
        [Tooltip("ボーナス時の冷却時間の倍率です。")] [Min(0.01f)] public float bonusCooling = 1.7f;

        [Header("区間ごとの時間（秒）")]
        [Tooltip("発光が消えるまでの秒数です。")] [Min(0.01f)] public float cooling = 0.65f;
        [Tooltip("冷却完了後に黒い溝を残す秒数です。")] [Min(0)] public float retention = 4;
        [Tooltip("残留後に透明になるまでの秒数です。")] [Min(0.01f)] public float fade = 1.25f;
    }
}
