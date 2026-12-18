using System.Collections.Generic;
using UnityEngine;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// Renderer単位でPixel描画先を管理する。
    /// GameObject.layerは変更せず、Rendering Layerを使用する。
    /// </summary>
    [ExecuteAlways]
    public sealed class PixelRenderLayerManager : MonoBehaviour
    {
        [Header("Camera")]
        [SerializeField] private Camera _targetCamera;

        [Header("Distance")]
        [SerializeField, Min(0f)] private float _nearDistance = 10f;
        [SerializeField, Min(0f)] private float _farDistance = 30f;

        [Header("Dynamic Renderer Discovery")]
        [SerializeField, Min(0.01f)] private float _discoveryInterval = 0.25f;

        private readonly HashSet<Renderer> _renderers = new();
        private readonly List<Renderer> _removedRenderers = new();

        // Play中に変更したRendererの元のRendering Layerを保存する。
        private readonly Dictionary<Renderer, uint> _originalMasks = new();

        private float _nextDiscoveryTime;

        private void OnEnable()
        {
            DiscoverRenderers();
            _nextDiscoveryTime = 0f;

            if (Application.isPlaying && _targetCamera != null)
                RefreshForCamera(_targetCamera);
        }

        private void LateUpdate()
        {
            // Edit Modeの更新はEditor Capture側で行う。
            if (!Application.isPlaying || _targetCamera == null) return;

            // Overrideがない動的生成物も一定間隔で収集する。
            if (Time.unscaledTime >= _nextDiscoveryTime)
            {
                DiscoverRenderers();
                _nextDiscoveryTime = Time.unscaledTime + _discoveryInterval;
            }

            RefreshForCamera(_targetCamera);
        }

        /// <summary>
        /// 自身と子のRendererを登録する。
        /// Play中は登録直後に描画先を反映する。
        /// </summary>
        public void RegisterHierarchy(Transform root)
        {
            if (root == null) return;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);

            foreach (Renderer renderer in renderers)
            {
                if (renderer == null) continue;

                _renderers.Add(renderer);

                // EditorではCapture時以外にRendering Layerを変更しない。
                if (Application.isPlaying &&
                    isActiveAndEnabled &&
                    _targetCamera != null)
                {
                    RefreshRenderer(renderer, _targetCamera);
                }
            }
        }

        /// <summary>
        /// シーン内のRendererを収集する。
        /// </summary>
        [ContextMenu("Refresh Pixel Renderers")]
        public void DiscoverRenderers()
        {
            Renderer[] renderers = FindObjectsByType<Renderer>(
                FindObjectsInactive.Include,
                FindObjectsSortMode.None);

            foreach (Renderer renderer in renderers)
            {
                if (renderer != null)
                {
                    _renderers.Add(renderer);
                }
            }
        }

        /// <summary>
        /// Editor Capture用にRendererの収集と振り分けを行う。
        /// </summary>
        public void DiscoverAndRefresh(Camera camera)
        {
            DiscoverRenderers();
            RefreshForCamera(camera);
        }

        /// <summary>
        /// 指定Cameraの位置を基準に全登録Rendererを更新する。
        /// </summary>
        public void RefreshForCamera(Camera camera)
        {
            if (camera == null || !isActiveAndEnabled) return;

            _removedRenderers.Clear();

            foreach (Renderer renderer in _renderers)
            {
                if (renderer == null)
                {
                    _removedRenderers.Add(renderer);
                    continue;
                }

                RefreshRenderer(renderer, camera);
            }

            // 破棄されたRendererの参照を解放する。
            foreach (Renderer renderer in _removedRenderers)
            {
                _renderers.Remove(renderer);
                _originalMasks.Remove(renderer);
            }
        }

        /// <summary>
        /// 単一Rendererの描画先を決定して適用する。
        /// </summary>
        private void RefreshRenderer(Renderer renderer, Camera camera)
        {
            if (renderer == null) return;

            // Canvas配下のRendererはPixel振り分け対象外にする。
            if (renderer.GetComponentInParent<Canvas>(true) != null)
            {
                if (Application.isPlaying)
                {
                    RestoreOriginalPixelBits(renderer);
                }

                return;
            }

            // Sprite以外の透明Rendererも従来と同じ描画対象にする。
            // 距離振り分け非対応のRendererでは元のOpaqueグループを維持する。
            if (!IsSupported(renderer))
            {
                ApplyRenderingLayer(renderer, PixelRenderGroup.Auto);
                return;
            }

            PixelRenderOverride renderOverride = FindOverride(renderer.transform);
            PixelRenderGroup group = ResolveGroup(renderer, renderOverride, camera);

            ApplyRenderingLayer(renderer, group);
        }

        /// <summary>
        /// 最も近い有効なOverrideを取得する。
        /// 子のAuto指定も親の指定より優先する。
        /// </summary>
        private static PixelRenderOverride FindOverride(Transform target)
        {
            Transform current = target;

            while (current != null)
            {
                if (current.TryGetComponent(out PixelRenderOverride renderOverride) &&
                    renderOverride.isActiveAndEnabled)
                {
                    return renderOverride;
                }

                current = current.parent;
            }

            return null;
        }

        /// <summary>
        /// Rendererの描画グループを決定する。
        /// 平行投影ではカメラの奥行き方向を基準に判定する。
        /// </summary>
        private PixelRenderGroup ResolveGroup(
            Renderer renderer,
            PixelRenderOverride renderOverride,
            Camera camera)
        {
            // 手動指定を優先する。
            if (renderOverride != null &&
                renderOverride.Group != PixelRenderGroup.Auto)
            {
                return renderOverride.Group;
            }

            Bounds bounds = renderer.bounds;
            Vector3 forward = camera.transform.forward;
            Vector3 extents = bounds.extents;

            // RendererのBoundsをカメラの正面方向に投影する。
            float radius =
                Mathf.Abs(forward.x) * extents.x +
                Mathf.Abs(forward.y) * extents.y +
                Mathf.Abs(forward.z) * extents.z;

            // カメラから最も手前にある面までの奥行きを取得する。
            float centerDepth = Vector3.Dot(
                bounds.center - camera.transform.position,
                forward);

            float depth = Mathf.Max(0f, centerDepth - radius);

            if (depth < _nearDistance)
                return PixelRenderGroup.Near;

            if (depth < _farDistance)
                return PixelRenderGroup.Middle;

            return PixelRenderGroup.Far;
        }

        /// <summary>
        /// Pixel専用ビットのみを更新する。
        /// Play中は変更前のビットを保存する。
        /// </summary>
        private void ApplyRenderingLayer(Renderer renderer, PixelRenderGroup group)
        {
            uint currentMask = renderer.renderingLayerMask;

            uint groupMask = IsSupported(renderer)
                ? PixelRenderingLayerMask.GetMask(group)
                : currentMask & PixelRenderingLayerMask.ALL;

            uint transparentMask = renderer is SpriteRenderer
                ? PixelRenderingLayerMask.GetSpriteMask(group)
                : PixelRenderingLayerMask.TRANSPARENT_EFFECT;

            uint updatedMask =
                (currentMask & ~PixelRenderingLayerMask.MANAGED) |
                groupMask |
                transparentMask;

            if (currentMask == updatedMask) return;

            if (Application.isPlaying && !_originalMasks.ContainsKey(renderer))
            {
                _originalMasks.Add(renderer, currentMask);
            }

            renderer.renderingLayerMask = updatedMask;
        }

        /// <summary>
        /// Managerが変更したPixel専用ビットを元に戻す。
        /// 他のRendering Layerの変更は維持する。
        /// </summary>
        private void RestoreOriginalPixelBits(Renderer renderer)
        {
            if (renderer == null ||
                !_originalMasks.TryGetValue(renderer, out uint originalMask))
            {
                return;
            }

            uint currentMask = renderer.renderingLayerMask;

            uint restoredMask =
                (currentMask & ~PixelRenderingLayerMask.MANAGED) |
                (originalMask & PixelRenderingLayerMask.MANAGED);

            if (currentMask != restoredMask)
            {
                renderer.renderingLayerMask = restoredMask;
            }

            _originalMasks.Remove(renderer);
        }

        /// <summary>
        /// 距離別Pixel描画対象として扱うRendererを判定する。
        /// </summary>
        private static bool IsSupported(Renderer renderer)
        {
            return renderer is SpriteRenderer ||
                   renderer is MeshRenderer ||
                   renderer is SkinnedMeshRenderer ||
                   renderer is ParticleSystemRenderer ||
                   renderer is TrailRenderer ||
                   renderer is LineRenderer;
        }

        /// <summary>
        /// 描画対象となるSpriteRendererが存在するグループを返す。
        /// 空のSpriteグループの描画を省略するために使用する。
        /// </summary>
        public uint GetActiveSpriteGroups(Camera camera)
        {
            if (camera == null) return 0u;

            uint groups = 0u;

            foreach (Renderer renderer in _renderers)
            {
                if (renderer == null ||
                    renderer is not SpriteRenderer sprite ||
                    !sprite.enabled ||
                    !sprite.gameObject.activeInHierarchy ||
                    sprite.forceRenderingOff ||
                    sprite.sprite == null)
                {
                    continue;
                }

                if ((camera.cullingMask & (1 << sprite.gameObject.layer)) == 0)
                    continue;

                groups |= sprite.renderingLayerMask & PixelRenderingLayerMask.SPRITE_ALL;

                if (groups == PixelRenderingLayerMask.SPRITE_ALL)
                    break;
            }

            return groups;
        }

        private void OnValidate()
        {
            _nearDistance = Mathf.Max(0f, _nearDistance);
            _farDistance = Mathf.Max(_nearDistance, _farDistance);
            _discoveryInterval = Mathf.Max(0.01f, _discoveryInterval);
        }

        private void OnDisable()
        {
            // Edit ModeではPrefabやシーンの設定を書き換えない。
            if (Application.isPlaying)
            {
                foreach (KeyValuePair<Renderer, uint> entry in _originalMasks)
                {
                    Renderer renderer = entry.Key;

                    if (renderer == null) continue;

                    uint currentMask = renderer.renderingLayerMask;

                    uint restoredMask =
                        (currentMask & ~PixelRenderingLayerMask.MANAGED) |
                        (entry.Value & PixelRenderingLayerMask.MANAGED);

                    if (currentMask != restoredMask)
                    {
                        renderer.renderingLayerMask = restoredMask;
                    }
                }
            }

            _originalMasks.Clear();
            _removedRenderers.Clear();
            _renderers.Clear();
        }
    }
}
