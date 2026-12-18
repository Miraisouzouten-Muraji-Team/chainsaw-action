using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 攻撃予告の表示と、盾状態に応じたコアの発光を管理する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossAttackTelegraph : MonoBehaviour
    {
        private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly HashSet<BossAttackTelegraph> CoreWarnings = new();

        internal struct CoreRegion
        {
            public Renderer Renderer;
            public int SubMeshCount;
            public Vector3 Center;
            public float Strength;
            public float Progress;
        }

        private struct Core
        {
            public Renderer Renderer;
            public int SubMeshCount;
            public Color Tint;
            public Color Emission;
        }

        [Header("予告表示")]
        [SerializeField] private Transform indicator;
        [SerializeField, Range(0.1f, 1f)] private float startScaleRatio = 0.5f;

        [Header("Core")]
        [SerializeField] private Renderer[] coreRenderers;
        [SerializeField] private Color shieldedCoreColor = new(1f, 0.43f, 0.025f);
        [SerializeField, ColorUsage(false, true)] private Color shieldedCoreEmission = new(2.67f, 1.15f, 0.04f);

        [Header("Attack Warning")]
        [SerializeField] private bool enableWarning = true;
        [SerializeField, HideInInspector]
        [Tooltip("攻撃モーションまでの待機時間。予告を無効にしても適用します。")]
        private float coreWarningLeadTime = 0.2f;
        [SerializeField, Min(0f)] private float riseDuration = 0.04f;
        [SerializeField, Min(0f)] private float holdDuration = 0.04f;
        [SerializeField, Min(0f)] private float fadeDuration = 0.16f;
        [SerializeField, ColorUsage(false, true)] private Color coreWarningColor = new(1f, 0.88f, 0.72f);
        [SerializeField, Min(1f)] private float coreWarningIntensity = 4.8f;
        [SerializeField, Tooltip("上昇・減衰の進み具合を最終的な予告の強さに変換します。")]
        private AnimationCurve warningAnimationCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        private Vector3 initialScale;
        private Tween currentTween;
        private BossController boss;
        private BossHealth health;
        private BossShieldController shield;
        private BossDamageFlash[] damageFlashes;
        private readonly List<Core> cores = new();
        private MaterialPropertyBlock coreProperties;
        private bool? appliedShield;
        private bool coreWarning;
        private float coreWarningStarted;
        private float warningStrength;
        private float warningProgress;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private bool previewing;
        private bool? previewShield;
        private BossStateType? previewState;
#endif

        private float WarningDuration => riseDuration + holdDuration + fadeDuration;

        private void Awake()
        {
            boss = GetComponent<BossController>();
            health = GetComponent<BossHealth>();
            shield = GetComponent<BossShieldController>();
            damageFlashes = GetComponentsInChildren<BossDamageFlash>(true);
            coreProperties = new MaterialPropertyBlock();
            if (coreRenderers != null)
            {
                foreach (Renderer core in coreRenderers)
                {
                    Material material = core != null ? core.sharedMaterial : null;
                    if (material == null || !material.HasProperty(EmissionColor) || !material.HasProperty(BaseColor))
                        continue;

                    Mesh mesh = core is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                        : core.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    cores.Add(new Core
                    {
                        Renderer = core,
                        SubMeshCount = mesh != null ? mesh.subMeshCount : 1,
                        Tint = material.GetColor(BaseColor),
                        Emission = material.GetColor(EmissionColor)
                    });
                }
            }

            if (indicator == null) { return; }
            initialScale = indicator.localScale;
            indicator.gameObject.SetActive(false);
        }

        internal float BeginCoreWarning()
        {
            if (CanStartWarning())
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (previewing)
                    EndCoreWarning();
#endif
                if (!coreWarning)
                    StartCoreWarning();
            }

            return boss != null && boss.Parameters != null && boss.Parameters.HasMigratedTuning
                ? boss.Parameters.AttackWarningLeadTime : coreWarningLeadTime;
        }

        private bool CanStartWarning() => isActiveAndEnabled && enableWarning && cores.Count > 0 &&
            WarningDuration > 0f && (boss == null || boss.isActiveAndEnabled) && (health == null || !health.IsDead);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal void PreviewCoreWarning(bool? hasShield)
        {
            BossStateType? state = boss?.StateMachine?.CurrentType;
            if (!Application.isPlaying || coreWarning || !CanStartWarning() || state == BossStateType.Attack)
                return;

            previewing = true;
            previewShield = hasShield;
            previewState = state;
            StartCoreWarning();
        }

        private bool PreviewStateChanged() => previewing && previewState != boss?.StateMachine?.CurrentType;
#endif

        private void StartCoreWarning()
        {
            coreWarning = true;
            coreWarningStarted = Time.time;
            CoreWarnings.Add(this);
            UpdateCoreWarning(0f);
        }

        private void LateUpdate()
        {
            if (coreWarning)
            {
                float elapsed = Time.time - coreWarningStarted;
                bool finished = elapsed >= WarningDuration || !CanStartWarning();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                finished |= PreviewStateChanged();
#endif
                if (finished)
                    EndCoreWarning();
                else
                    UpdateCoreWarning(elapsed);
                return;
            }

            bool hasShield = shield != null && shield.IsActive;
            if (appliedShield != hasShield)
                ApplyCoreColors();
        }

        private void UpdateCoreWarning(float elapsed)
        {
            warningProgress = Mathf.Clamp01(elapsed / WarningDuration);
            float fadeStart = riseDuration + holdDuration;
            float envelope = 1f;
            if (elapsed < riseDuration)
                envelope = elapsed / riseDuration;
            else if (elapsed >= fadeStart && fadeDuration > 0f)
                envelope = 1f - (elapsed - fadeStart) / fadeDuration;

            warningStrength = warningAnimationCurve == null || warningAnimationCurve.length == 0
                ? Mathf.Clamp01(envelope)
                : Mathf.Clamp01(warningAnimationCurve.Evaluate(envelope));
            ApplyCoreColors();
        }

        internal static void CollectWarningCoreRegions(Camera camera, List<CoreRegion> regions)
        {
            regions.Clear();
            foreach (BossAttackTelegraph warning in CoreWarnings)
            {
                if (warning == null || warning.warningStrength <= 0f)
                    continue;

                foreach (Core part in warning.cores)
                {
                    Renderer core = part.Renderer;
                    if (core == null || !core.enabled || !core.gameObject.activeInHierarchy || core.forceRenderingOff ||
                        (camera.cullingMask & (1 << core.gameObject.layer)) == 0)
                        continue;

                    Vector3 center = core.bounds.center;
                    Vector3 viewport = camera.WorldToViewportPoint(center);
                    if (viewport.z <= camera.nearClipPlane || viewport.z >= camera.farClipPlane ||
                        viewport.x < 0f || viewport.x >= 1f || viewport.y < 0f || viewport.y >= 1f)
                        continue;

                    regions.Add(new CoreRegion
                    {
                        Renderer = core,
                        SubMeshCount = part.SubMeshCount,
                        Center = center,
                        Strength = warning.warningStrength,
                        Progress = warning.warningProgress
                    });
                }
            }
        }

        private void ApplyCoreColors()
        {
            bool hasShield = shield != null && shield.IsActive;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            hasShield = previewShield ?? hasShield;
#endif
            appliedShield = hasShield;
            foreach (Core part in cores)
            {
                Renderer core = part.Renderer;
                if (core == null)
                    continue;

                Color tint = hasShield ? shieldedCoreColor : part.Tint;
                Color normalEmission = hasShield ? shieldedCoreEmission : part.Emission;
                Color peak = coreWarningColor * (Mathf.Max(1f, normalEmission.maxColorComponent) * coreWarningIntensity);
                WriteCoreProperties(core, tint, Color.Lerp(normalEmission, peak, warningStrength));
            }
        }

        private void WriteCoreProperties(Renderer core, Color tint, Color emission)
        {
            foreach (BossDamageFlash flash in damageFlashes)
            {
                if (flash == null || !flash.TryGetStoredRendererBlock(core, out var stored, out bool white))
                    continue;

                // 白素材に付け替え中も、復元用のブロックには最新の発光を保持する。
                SetCoreColors(stored, tint, emission);
                if (white)
                    return;
                break;
            }

            core.GetPropertyBlock(coreProperties);
            SetCoreColors(coreProperties, tint, emission);
            core.SetPropertyBlock(coreProperties);
        }

        private static void SetCoreColors(MaterialPropertyBlock block, Color tint, Color emission)
        {
            block.SetColor(BaseColor, tint);
            block.SetColor(EmissionColor, emission);
        }

        /// <summary>
        /// 攻撃予告を表示し、予備動作の時間に合わせて拡大する。
        /// </summary>
        public void Show(float preparationTime)
        {
            if (indicator == null) { return; }

            currentTween?.Kill();
            currentTween = null;

            indicator.gameObject.SetActive(true);
            indicator.localScale = initialScale * startScaleRatio;
            if (preparationTime <= 0f)
            {
                indicator.localScale = initialScale;
                return;
            }

            currentTween = indicator.DOScale(initialScale, preparationTime).SetEase(Ease.OutQuad);
        }

        /// <summary>
        /// 攻撃予告を終了する。
        /// </summary>
        public void Hide()
        {
            EndCoreWarning();
            currentTween?.Kill();
            currentTween = null;

            if (indicator == null) { return; }
            indicator.localScale = initialScale;
            indicator.gameObject.SetActive(false);
        }

        private void EndCoreWarning()
        {
            if (!coreWarning)
                return;

            coreWarning = false;
            warningStrength = 0f;
            CoreWarnings.Remove(this);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            previewing = false;
            previewShield = null;
#endif
            ApplyCoreColors();
        }

        private void OnDisable() => Hide();
        private void OnDestroy() => CoreWarnings.Remove(this);
    }
}
