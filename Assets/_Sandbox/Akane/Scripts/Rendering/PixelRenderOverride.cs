using UnityEngine;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// ピクセル描画時の解像度グループ。
    /// Autoの場合はカメラとの距離で決定する。
    /// </summary>
    public enum PixelRenderGroup
    {
        Auto,
        Near,
        Middle,
        Far
    }

    /// <summary>
    /// 3Dオブジェクトの描画先を指定する。
    /// 親の設定は子に継承され、子の個別設定を優先する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PixelRenderOverride : MonoBehaviour
    {
        [SerializeField] private PixelRenderGroup _group = PixelRenderGroup.Auto;
        [SerializeField, Tooltip("Autoの静止MeshRenderer用。移動・変形するオブジェクトでは無効にしてください。")]
        private bool _fixedBounds;

        public PixelRenderGroup Group => _group;
        public bool FixedBounds => _fixedBounds;

        /// <summary>
        /// 実行中に描画グループを変更する。
        /// </summary>
        public void SetGroup(PixelRenderGroup group)
        {
            if (_group == group) return;
            _group = group;
            NotifyManager();
        }

        private void OnEnable()
        {
            NotifyManager();
        }

        /// <summary>
        /// Overrideの無効化を描画先へ反映する。
        /// </summary>
        private void OnDisable()
        {
            NotifyManager();
        }

        private void OnTransformChildrenChanged()
        {
            NotifyManager();
        }

        private void OnTransformParentChanged()
        {
            NotifyManager();
        }

        private void OnValidate()
        {
            PixelRenderLayerManager.NotifyOverrideValidated();
        }

        /// <summary>
        /// 自身と子のRendererをManagerへ登録する。
        /// </summary>
        private void NotifyManager()
        {
            if (Application.IsPlaying(gameObject))
                PixelRenderLayerManager.NotifyHierarchyChanged(transform);
        }
    }
}
