using System.Collections.Generic;
using System.Threading;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Rendering.Pixel
{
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

        private static readonly ProfilerMarker DISCOVERY = new("PixelRenderLayer.Discovery");
        private static readonly ProfilerMarker REGISTER = new("PixelRenderLayer.Register");
        private static readonly ProfilerMarker CLASSIFY = new("PixelRenderLayer.Classify");
        private static readonly ProfilerMarker UPDATE_DYNAMIC = new("PixelRenderLayer.UpdateDynamic");
        private static readonly ProfilerMarker UPDATE_STATIC = new("PixelRenderLayer.UpdateStatic");
        private static readonly ProfilerMarker APPLY_MASK = new("PixelRenderLayer.ApplyMask");
        private static readonly ProfilerMarker REMOVE_DESTROYED = new("PixelRenderLayer.RemoveDestroyed");

        private sealed class Registration
        {
            public Renderer Renderer;
            public GameObject GameObject;
            public HierarchySettings Settings;
            public PixelRenderGroup Group;
            public Bounds Bounds;
            public float StaticFrontDepth;
            public uint OriginalBits;
            public uint AppliedBits;
            public bool OwnsBits;
            public bool IsSprite;
            public bool SupportsDistance;
            public bool IsStatic;
        }

        private struct HierarchySettings
        {
            public PixelRenderGroup Group;
            public bool Canvas;
            public bool FixedBounds;
        }

        private readonly Dictionary<Renderer, Registration> _registered = new();
        private readonly HashSet<Registration> _dynamic = new();
        private readonly HashSet<Registration> _static = new();
        private readonly HashSet<Registration> _sprites = new();
        private readonly List<Renderer> _destroyed = new();
        private readonly List<GameObject> _roots = new();
        private readonly List<Renderer> _found = new();
        private readonly Dictionary<Transform, HierarchySettings> _hierarchy = new();
        private readonly HashSet<Transform> _dirtyRoots = new();

        private Scene _persistentScene;
        private Camera _observedCamera;
        private Camera _classifiedCamera;
        private Vector3 _forward;
        private Vector3 _absoluteForward;
        private Vector3 _cameraPosition;
        private float _cameraDepth;
        private float _classifiedNear;
        private float _classifiedFar;
        private float _nextDiscoveryTime;
        private int _overrideVersion;
        private bool _running;
        private bool _runtime;

        private static int s_overrideVersion;
        private static event System.Action<Transform> HierarchyChanged;
        private static event System.Action<Camera> PixelRenderingChanged;

        private void OnEnable()
        {
            if (!Application.IsPlaying(gameObject)) return;
            _runtime = true;

            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            HierarchyChanged += QueueHierarchy;
            PixelRenderingChanged += OnPixelRenderingChanged;
            UpdateRunningState();
        }

        private void OnDisable()
        {
            _runtime = false;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            HierarchyChanged -= QueueHierarchy;
            PixelRenderingChanged -= OnPixelRenderingChanged;
            StopTracking();
        }

        internal static void NotifyPixelRenderingChanged(Camera camera)
        {
            PixelRenderingChanged?.Invoke(camera);
        }

        public static void NotifyHierarchyChanged(Transform root)
        {
            if (root != null) HierarchyChanged?.Invoke(root);
        }

        internal static void NotifyOverrideValidated()
        {
            Interlocked.Increment(ref s_overrideVersion);
        }

        private void OnPixelRenderingChanged(Camera camera)
        {
            if (camera == _targetCamera) UpdateRunningState();
        }

        private void UpdateRunningState()
        {
            _observedCamera = _targetCamera;
            bool shouldRun = _targetCamera != null &&
                (!_targetCamera.TryGetComponent(out PixelLayerRenderController controller) ||
                 controller.PixelRenderingEnabled);

            if (shouldRun == _running) return;

            if (!shouldRun)
            {
                StopTracking();
                return;
            }

            if (!_persistentScene.IsValid())
            {
                // SceneManagerの一覧に含まれない永続シーンも補完検索の対象にする。
                GameObject probe = new("Pixel Rendering Scene Probe") { hideFlags = HideFlags.HideInHierarchy };
                DontDestroyOnLoad(probe);
                _persistentScene = probe.scene;
                Destroy(probe);
            }

            _running = true;
            DiscoverRenderers();
        }

        private void StopTracking()
        {
            foreach (Registration entry in _registered.Values)
                RestoreOriginalPixelBits(entry);

            _running = false;
            _classifiedCamera = null;
            _registered.Clear();
            _dynamic.Clear();
            _static.Clear();
            _sprites.Clear();
            _dirtyRoots.Clear();
        }

        private void LateUpdate()
        {
            if (!_runtime) return;
            if (!ReferenceEquals(_observedCamera, _targetCamera)) UpdateRunningState();
            if (!_running || _targetCamera == null) return;

            bool refreshStatic = CacheCamera(out bool forwardChanged);
            if (Time.unscaledTime >= _nextDiscoveryTime ||
                _overrideVersion != Volatile.Read(ref s_overrideVersion))
            {
                DiscoverLoadedScenes();
                RemoveDestroyed();
                _nextDiscoveryTime = Time.unscaledTime + _discoveryInterval;
            }

            if (_dirtyRoots.Count != 0)
            {
                using var marker = REGISTER.Auto();
                foreach (Transform root in _dirtyRoots)
                {
                    if (root != null) ScanHierarchy(root.gameObject);
                }

                _dirtyRoots.Clear();
                _hierarchy.Clear();
            }

            if (refreshStatic)
            {
                using (UPDATE_STATIC.Auto())
                {
                    foreach (Registration entry in _static)
                    {
                        if (entry.Renderer != null) UpdateStatic(entry, forwardChanged);
                    }
                }
            }

            using (UPDATE_DYNAMIC.Auto())
            {
                foreach (Registration entry in _dynamic)
                {
                    if (entry.Renderer != null && entry.GameObject.activeInHierarchy)
                        ClassifyDynamic(entry);
                }
            }
        }

        private void QueueHierarchy(Transform root)
        {
            if (_running && root != null) _dirtyRoots.Add(root);
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!_running) return;

            // LateUpdateでカメラとシーン初期化が確定してから登録する。
            _nextDiscoveryTime = 0f;
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (_running) RemoveDestroyed();
        }

        [ContextMenu("Refresh Pixel Renderers")]
        public void DiscoverRenderers()
        {
            if (!_running) return;
            DiscoverLoadedScenes();
            RemoveDestroyed();
            _nextDiscoveryTime = Time.unscaledTime + _discoveryInterval;
        }

        private void DiscoverLoadedScenes()
        {
            using var marker = DISCOVERY.Auto();
            _overrideVersion = Volatile.Read(ref s_overrideVersion);
            _dirtyRoots.Clear();
            // 通知できない外部生成、Canvasの追加、祖先の付け替えも拾う。
            if (_classifiedCamera == null) CacheCamera(out _);
            for (int i = 0; i < SceneManager.sceneCount; i++)
                ScanScene(SceneManager.GetSceneAt(i));
            ScanScene(_persistentScene);
            _hierarchy.Clear();
        }

        private void ScanScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded) return;

            scene.GetRootGameObjects(_roots);
            foreach (GameObject root in _roots)
                ScanHierarchy(root);
            _roots.Clear();
        }

        private void ScanHierarchy(GameObject root)
        {
            root.GetComponentsInChildren(true, _found);
            foreach (Renderer renderer in _found)
            {
                if (renderer != null) Register(renderer, GetHierarchySettings(renderer.transform));
            }

            _found.Clear();
        }

        private HierarchySettings GetHierarchySettings(Transform target)
        {
            if (_hierarchy.TryGetValue(target, out HierarchySettings settings)) return settings;

            Transform parent = target.parent;
            settings = parent == null ? default : GetHierarchySettings(parent);
            if (!settings.Canvas) settings.Canvas = target.TryGetComponent<Canvas>(out _);
            if (!settings.Canvas &&
                target.TryGetComponent(out PixelRenderOverride renderOverride) &&
                renderOverride.enabled)
            {
                // 非アクティブ階層でも、再有効化時に有効になるOverrideを先に反映する。
                settings.Group = renderOverride.Group;
                settings.FixedBounds = renderOverride.FixedBounds;
            }

            _hierarchy.Add(target, settings);
            return settings;
        }

        private void Register(Renderer renderer, HierarchySettings settings)
        {
            bool isNew = !_registered.TryGetValue(renderer, out Registration entry);
            if (isNew)
            {
                entry = new Registration
                {
                    Renderer = renderer,
                    GameObject = renderer.gameObject,
                    IsSprite = renderer is SpriteRenderer,
                    SupportsDistance = IsSupported(renderer)
                };
                _registered.Add(renderer, entry);
                if (entry.IsSprite) _sprites.Add(entry);
            }

            bool auto = !settings.Canvas && entry.SupportsDistance && settings.Group == PixelRenderGroup.Auto;
            bool isStatic = auto && renderer is MeshRenderer &&
                (settings.FixedBounds || renderer.isPartOfStaticBatch);
            bool settingsChanged = isNew || entry.Settings.Canvas != settings.Canvas ||
                entry.Settings.Group != settings.Group || entry.IsStatic != isStatic;

            if (settingsChanged)
            {
                using var marker = REGISTER.Auto();
                _static.Remove(entry);
                _dynamic.Remove(entry);
                entry.Settings = settings;
                entry.IsStatic = isStatic;

                if (settings.Canvas)
                {
                    RestoreOriginalPixelBits(entry);
                    return;
                }

                if (auto)
                {
                    using var classify = CLASSIFY.Auto();
                    if (isStatic)
                    {
                        _static.Add(entry);
                        entry.Bounds = renderer.bounds;
                        UpdateStatic(entry, true, true);
                    }
                    else
                    {
                        _dynamic.Add(entry);
                        ClassifyDynamic(entry, true);
                    }
                    return;
                }

                ApplyRenderingLayer(entry, entry.SupportsDistance ? settings.Group : PixelRenderGroup.Auto);
            }
            else if (isStatic)
            {
                // Boundsの明示的な変更やプール再利用時の形状変更を検出する。
                Bounds bounds = renderer.bounds;
                if (!entry.Bounds.Equals(bounds))
                {
                    entry.Bounds = bounds;
                    UpdateStatic(entry, true);
                }
            }
        }

        private bool CacheCamera(out bool forwardChanged)
        {
            Transform cameraTransform = _targetCamera.transform;
            Vector3 forward = cameraTransform.forward;
            Vector3 position = cameraTransform.position;
            float cameraDepth = Vector3.Dot(position, forward);
            // 横スクロールによる浮動小数点誤差では静的グループを再分類しない。
            forwardChanged = !_forward.Equals(forward);
            bool cameraChanged = _classifiedCamera != _targetCamera || forwardChanged ||
                Mathf.Abs(cameraDepth - _cameraDepth) > 0.0001f ||
                _classifiedNear != _nearDistance || _classifiedFar != _farDistance;

            _cameraPosition = position;
            if (!cameraChanged) return false;

            _classifiedCamera = _targetCamera;
            _forward = forward;
            _absoluteForward = new Vector3(Mathf.Abs(forward.x), Mathf.Abs(forward.y), Mathf.Abs(forward.z));
            _cameraDepth = cameraDepth;
            _classifiedNear = _nearDistance;
            _classifiedFar = _farDistance;
            return true;
        }

        private void UpdateStatic(Registration entry, bool updateProjection, bool forceApply = false)
        {
            if (updateProjection)
            {
                Bounds bounds = entry.Bounds;
                entry.StaticFrontDepth = Vector3.Dot(bounds.center, _forward) -
                    Vector3.Dot(bounds.extents, _absoluteForward);
            }

            PixelRenderGroup group = ResolveGroup(entry.StaticFrontDepth - _cameraDepth);
            if (forceApply || group != entry.Group) ApplyRenderingLayer(entry, group);
        }

        private void ClassifyDynamic(Registration entry, bool forceApply = false)
        {
            Bounds bounds = entry.Renderer.bounds;
            float depth = Vector3.Dot(bounds.center - _cameraPosition, _forward) -
                Vector3.Dot(bounds.extents, _absoluteForward);
            PixelRenderGroup group = ResolveGroup(depth);
            if (forceApply || group != entry.Group) ApplyRenderingLayer(entry, group);
        }

        private PixelRenderGroup ResolveGroup(float depth)
        {
            depth = Mathf.Max(0f, depth);
            if (depth < _nearDistance) return PixelRenderGroup.Near;
            if (depth < _farDistance) return PixelRenderGroup.Middle;
            return PixelRenderGroup.Far;
        }

        private void ApplyRenderingLayer(Registration entry, PixelRenderGroup group)
        {
            using var marker = APPLY_MASK.Auto();
            entry.Group = group;
            uint current = entry.Renderer.renderingLayerMask;
            uint currentBits = current & PixelRenderingLayerMask.MANAGED;
            uint desiredBits = GetPixelBits(current, group, entry.SupportsDistance, entry.IsSprite);
            if (entry.OwnsBits)
            {
                uint externallyChanged = currentBits ^ entry.AppliedBits;
                entry.OriginalBits = (entry.OriginalBits & ~externallyChanged) | (currentBits & externallyChanged);
            }
            else if (currentBits != desiredBits)
            {
                entry.OriginalBits = currentBits;
                entry.OwnsBits = true;
            }

            entry.AppliedBits = desiredBits;
            if (currentBits != desiredBits)
                entry.Renderer.renderingLayerMask = (current & ~PixelRenderingLayerMask.MANAGED) | desiredBits;
        }

        private static uint GetPixelBits(uint current, PixelRenderGroup group, bool supportsDistance, bool isSprite)
        {
            uint opaque = supportsDistance ? PixelRenderingLayerMask.GetMask(group) : current & PixelRenderingLayerMask.ALL;
            return opaque | (isSprite ? PixelRenderingLayerMask.GetSpriteMask(group) : PixelRenderingLayerMask.TRANSPARENT_EFFECT);
        }

        private static void RestoreOriginalPixelBits(Registration entry)
        {
            if (!entry.OwnsBits || entry.Renderer == null) return;

            uint current = entry.Renderer.renderingLayerMask;
            uint ownedBits = (entry.OriginalBits ^ entry.AppliedBits) & ~(current ^ entry.AppliedBits);
            uint restored = (current & ~ownedBits) | (entry.OriginalBits & ownedBits);
            if (restored != current) entry.Renderer.renderingLayerMask = restored;
            entry.OwnsBits = false;
        }

        private void RemoveDestroyed()
        {
            using var marker = REMOVE_DESTROYED.Auto();
            foreach (Renderer renderer in _registered.Keys)
                if (renderer == null) _destroyed.Add(renderer);

            foreach (Renderer renderer in _destroyed)
            {
                Registration entry = _registered[renderer];
                _dynamic.Remove(entry);
                _static.Remove(entry);
                _sprites.Remove(entry);
                _registered.Remove(renderer);
            }

            _destroyed.Clear();
        }

        private static bool IsSupported(Renderer renderer)
        {
            return renderer is SpriteRenderer or MeshRenderer or SkinnedMeshRenderer or
                ParticleSystemRenderer or TrailRenderer or LineRenderer;
        }

        public uint GetActiveSpriteGroups(Camera camera)
        {
            if (camera == null) return 0u;

            uint groups = 0u;
            int cullingMask = camera.cullingMask;
            foreach (Registration entry in _sprites)
            {
                SpriteRenderer sprite = (SpriteRenderer)entry.Renderer;
                if (sprite == null || !sprite.enabled || !sprite.gameObject.activeInHierarchy ||
                    sprite.forceRenderingOff || sprite.sprite == null ||
                    (cullingMask & (1 << sprite.gameObject.layer)) == 0) continue;

                groups |= sprite.renderingLayerMask & PixelRenderingLayerMask.SPRITE_ALL;
                if (groups == PixelRenderingLayerMask.SPRITE_ALL) break;
            }

            return groups;
        }

#if UNITY_EDITOR
        public void ApplyPreviewLayers(Camera camera, Dictionary<Renderer, uint> originalMasks)
        {
            if (camera == null || !isActiveAndEnabled) return;

            Transform cameraTransform = camera.transform;
            Vector3 position = cameraTransform.position;
            Vector3 forward = cameraTransform.forward;
            Vector3 absoluteForward = new(Mathf.Abs(forward.x), Mathf.Abs(forward.y), Mathf.Abs(forward.z));

            foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (renderer.GetComponentInParent<Canvas>(true) != null) continue;

                bool supported = IsSupported(renderer);
                PixelRenderGroup group = PixelRenderGroup.Auto;
                if (supported)
                {
                    for (Transform target = renderer.transform; target != null; target = target.parent)
                    {
                        if (!target.TryGetComponent(out PixelRenderOverride renderOverride) ||
                            !renderOverride.isActiveAndEnabled) continue;

                        group = renderOverride.Group;
                        break;
                    }

                    if (group == PixelRenderGroup.Auto)
                    {
                        Bounds bounds = renderer.bounds;
                        group = ResolveGroup(Vector3.Dot(bounds.center - position, forward) -
                            Vector3.Dot(bounds.extents, absoluteForward));
                    }
                }

                uint current = renderer.renderingLayerMask;
                uint updated = (current & ~PixelRenderingLayerMask.MANAGED) |
                    GetPixelBits(current, group, supported, renderer is SpriteRenderer);
                if (updated == current) continue;
                originalMasks.Add(renderer, current);
                renderer.renderingLayerMask = updated;
            }
        }
#endif

        private void OnValidate()
        {
            _nearDistance = Mathf.Max(0f, _nearDistance);
            _farDistance = Mathf.Max(_nearDistance, _farDistance);
            _discoveryInterval = Mathf.Max(0.01f, _discoveryInterval);
        }
    }
}
