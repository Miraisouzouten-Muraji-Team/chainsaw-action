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

        [Header("予告表示")]
        [SerializeField] private Transform indicator;
        [SerializeField, Range(0.1f, 1f)]
        private float startScaleRatio = 0.5f;

        [Header("コアの攻撃予告")]
        [SerializeField] private Renderer[] coreRenderers;
        [SerializeField] private Color shieldedCoreColor = new(1f, 0.43f, 0.025f);
        [SerializeField, ColorUsage(false, true)] private Color shieldedCoreEmission = new(2.67f, 1.15f, 0.04f);
        [SerializeField, Min(0f)] private float coreWarningLeadTime = 0.2f;
        [SerializeField, Min(1f)] private float coreWarningIntensity = 4.8f;
        [SerializeField, Min(0.01f)] private float coreWarningFlashDuration = 0.24f;

        private Vector3 initialScale;
        private Tween currentTween;
        private BossShieldController shield;
        private MaterialPropertyBlock coreProperties;
        private Color unshieldedCoreColor;
        private Color unshieldedCoreEmission;
        private bool coreWarning;
        private float coreWarningStarted;

        private void Awake()
        {
            shield = GetComponent<BossShieldController>();
            if (coreRenderers != null)
            {
                foreach (Renderer core in coreRenderers)
                {
                    Material material = core != null ? core.sharedMaterial : null;
                    if (material == null || !material.HasProperty(EmissionColor) || !material.HasProperty(BaseColor))
                        continue;

                    // 盾なしの色は、Prefabに設定されているコア素材から引き継ぐ。
                    unshieldedCoreColor = material.GetColor(BaseColor);
                    unshieldedCoreEmission = material.GetColor(EmissionColor);
                    coreProperties = new MaterialPropertyBlock();
                    break;
                }
            }

            if (indicator == null) { return; }

            initialScale = indicator.localScale;
            indicator.gameObject.SetActive(false);
        }

        internal float BeginCoreWarning()
        {
            if (!isActiveAndEnabled || coreProperties == null)
                return 0f;

            coreWarning = true;
            coreWarningStarted = Time.time;
            CoreWarnings.Add(this);
            ApplyCoreColors();
            return coreWarningLeadTime;
        }

        private void LateUpdate()
        {
            if (coreWarning && Time.time - coreWarningStarted >= coreWarningFlashDuration)
                EndCoreWarning();

            ApplyCoreColors();
        }

        private float WarningStrength()
        {
            if (!coreWarning)
                return 0f;

            float time = Time.time - coreWarningStarted;
            float duration = Mathf.Max(0.01f, coreWarningFlashDuration);
            float rise = duration * 0.22f;
            return time < rise ? Mathf.SmoothStep(0.45f, 1f, time / rise)
                : Mathf.SmoothStep(1f, 0f, (time - rise) / (duration - rise));
        }

        internal static int CollectWarningCoreRegions(Camera camera, Vector4[] regions)
        {
            int count = 0;
            foreach (BossAttackTelegraph warning in CoreWarnings)
            {
                if (warning == null || warning.WarningStrength() <= 0f)
                    continue;

                foreach (Renderer core in warning.coreRenderers)
                {
                    if (count == regions.Length)
                        return count;

                    if (core == null || !core.enabled || !core.gameObject.activeInHierarchy || core.forceRenderingOff ||
                        (camera.cullingMask & (1 << core.gameObject.layer)) == 0)
                        continue;

                    Bounds bounds = core.bounds;
                    Vector3 center = camera.WorldToViewportPoint(bounds.center);
                    if (center.z <= camera.nearClipPlane || center.z >= camera.farClipPlane)
                        continue;

                    float radius = Mathf.Max(bounds.extents.x, bounds.extents.y, bounds.extents.z);
                    Vector3 horizontal = camera.WorldToViewportPoint(bounds.center + camera.transform.right * radius);
                    Vector3 vertical = camera.WorldToViewportPoint(bounds.center + camera.transform.up * radius);
                    regions[count++] = new Vector4(center.x, center.y, horizontal.x - center.x, vertical.y - center.y);
                }
            }
            return count;
        }

        private void ApplyCoreColors()
        {
            if (coreProperties == null)
                return;

            bool hasShield = shield != null && shield.IsActive;
            Color tint = hasShield ? shieldedCoreColor : unshieldedCoreColor;
            Color emission = hasShield ? shieldedCoreEmission : unshieldedCoreEmission;
            float warning = WarningStrength();
            emission *= Mathf.Lerp(1f, coreWarningIntensity, warning);
            emission += new Color(0.85f, 0.78f, 0.65f, 0f) * warning;

            foreach (Renderer core in coreRenderers)
            {
                Material material = core != null ? core.sharedMaterial : null;
                // 被弾中は白フラッシュ素材に着色しない。
                if (material == null || !material.HasProperty(EmissionColor))
                    continue;

                core.GetPropertyBlock(coreProperties);
                coreProperties.SetColor(BaseColor, tint);
                coreProperties.SetColor(EmissionColor, emission);
                core.SetPropertyBlock(coreProperties);
            }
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
            ApplyCoreColors();
            currentTween?.Kill();
            currentTween = null;

            if (indicator == null) { return; }

            indicator.localScale = initialScale;
            indicator.gameObject.SetActive(false);
        }

        private void EndCoreWarning()
        {
            coreWarning = false;
            CoreWarnings.Remove(this);
        }

        private void OnDisable() => Hide();
    }
}
