using UnityEngine;

namespace Project.InGame.Boss
{
    public enum BossHitboxDebugScope
    {
        None,
        All,
        ActiveOnly
    }

    public enum BossHitboxDebugTiming
    {
        Always,
        DuringAttackWindow,
        OnActivation,
        OnActualHit
    }

    public enum BossHitboxDebugContent
    {
        ActualOnly,
        PreviewOnly,
        Both
    }

    /// <summary>
    /// 当たり判定をいつ、どの範囲まで表示するか設定する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossHitboxDebugSettings : MonoBehaviour
    {
        [Header("表示対象")]
        [SerializeField]
        private BossHitboxDebugScope scope = BossHitboxDebugScope.ActiveOnly;

        [Header("表示タイミング")]
        [SerializeField]
        private BossHitboxDebugTiming timing = BossHitboxDebugTiming.DuringAttackWindow;

        [Header("表示内容")]
        [SerializeField] private bool showVerticalSlashPreview = true;
        [SerializeField] private bool showThrustMesh = false;
        [SerializeField] private bool showInSceneView = true;
        [SerializeField] private bool showInGameView = true;

        [Header("表示時間と線の太さ")]
        [SerializeField, Min(0.01f)] private float momentDuration = 0.2f;
        [SerializeField, Range(1f, 5f)] private float lineWidth = 2f;

        [Header("色")]
        [SerializeField] private Color activeColor = Color.red;
        [SerializeField] private Color inactiveColor = Color.yellow;
        [SerializeField] private Color previewColor = Color.cyan;

        [Header("表示する種類")]
        [SerializeField]
        private BossHitboxDebugContent content = BossHitboxDebugContent.Both;

        public BossHitboxDebugContent Content => content;
        public BossHitboxDebugScope Scope => scope;
        public BossHitboxDebugTiming Timing => timing;
        public bool ShowVerticalSlashPreview => showVerticalSlashPreview;
        public bool ShowThrustMesh => showThrustMesh;
        public bool ShowInSceneView => showInSceneView;
        public bool ShowInGameView => showInGameView;
        public float MomentDuration => momentDuration;
        public float LineWidth => lineWidth;
        public Color ActiveColor => activeColor;
        public Color InactiveColor => inactiveColor;
        public Color PreviewColor => previewColor;

        /// <summary>
        /// 突きの攻撃判定メッシュを表示するか判定する。
        /// </summary>
        public bool ShouldShowThrustMesh =>
            scope != BossHitboxDebugScope.None &&
            content != BossHitboxDebugContent.PreviewOnly &&
            showInGameView &&
            showThrustMesh;
    }
}
