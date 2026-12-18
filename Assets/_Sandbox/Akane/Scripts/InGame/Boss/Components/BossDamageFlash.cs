using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 本体または盾の材質を、白と通常表示の間で短時間切り替える。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossDamageFlash : MonoBehaviour
    {
        [SerializeField] private Transform modelRoot;
        [SerializeField] private Renderer[] targetRenderers;
        [SerializeField] private Material whiteMaterial;
        [SerializeField, InspectorName("点滅の総時間（秒）"), Min(0f)] private float duration = 0.15f;
        [SerializeField, InspectorName("点滅間隔（秒）"), Min(0.01f)]
        [Tooltip("白と通常の材質を切り替えるまでの時間です。")]
        private float interval = 0.04f;

        private readonly List<FlashPart> activeParts = new();
        private float remaining;
        private float elapsed;
        private bool showingWhite;
        private bool suspended;

        private sealed class FlashPart
        {
            public Renderer Renderer;
            public Material[] OriginalMaterials;
            public Material[] WhiteMaterials;
            public MaterialPropertyBlock RendererBlock;
            public MaterialPropertyBlock[] SlotBlocks;
        }

        private void Awake()
        {
            // 本体モデルのRendererは盾と剣が手ボーンに移る前に取得する。
            if (modelRoot != null)
                targetRenderers = modelRoot.GetComponentsInChildren<Renderer>(true);
        }

        public void Play()
        {
            if (!isActiveAndEnabled || whiteMaterial == null || whiteMaterial.shader == null ||
                !whiteMaterial.shader.isSupported || targetRenderers == null || duration <= 0f)
                return;

            // 連続被弾では点滅の間隔を保ち、終了時刻を延ばす。
            remaining = duration;
            if (!suspended && activeParts.Count == 0)
                BeginFlash();
        }

        internal void SetSuspended(bool value)
        {
            if (suspended == value)
                return;

            suspended = value;
            if (suspended)
            {
                SetWhite(false);
                activeParts.Clear();
                elapsed = 0f;
            }
            else if (remaining > 0f && isActiveAndEnabled)
            {
                BeginFlash();
            }
        }

        private void BeginFlash()
        {
            foreach (Renderer target in targetRenderers)
            {
                if (target == null || !target.enabled || !target.gameObject.activeInHierarchy)
                    continue;

                Material[] original = target.sharedMaterials;
                if (original.Length == 0)
                    continue;

                var part = new FlashPart
                {
                    Renderer = target,
                    OriginalMaterials = original,
                    WhiteMaterials = new Material[original.Length],
                    RendererBlock = new MaterialPropertyBlock(),
                    SlotBlocks = new MaterialPropertyBlock[original.Length]
                };
                target.GetPropertyBlock(part.RendererBlock);
                for (int i = 0; i < original.Length; i++)
                {
                    part.WhiteMaterials[i] = whiteMaterial;
                    part.SlotBlocks[i] = new MaterialPropertyBlock();
                    target.GetPropertyBlock(part.SlotBlocks[i], i);
                }
                activeParts.Add(part);
            }

            if (activeParts.Count > 0)
                SetWhite(true);
            else
                Stop();
        }

        private void Update()
        {
            if (suspended || remaining <= 0f)
                return;

            remaining -= Time.deltaTime;
            if (remaining <= 0f)
            {
                Stop();
                return;
            }

            elapsed += Time.deltaTime;
            SetWhite(Mathf.FloorToInt(elapsed / Mathf.Max(0.01f, interval)) % 2 == 0);
        }

        private void SetWhite(bool white)
        {
            if (showingWhite == white)
                return;

            showingWhite = white;
            foreach (FlashPart part in activeParts)
            {
                Renderer target = part.Renderer;
                if (target == null)
                    continue;

                target.sharedMaterials = white ? part.WhiteMaterials : part.OriginalMaterials;
                target.SetPropertyBlock(white || part.RendererBlock.isEmpty ? null : part.RendererBlock);
                for (int i = 0; i < part.SlotBlocks.Length; i++)
                {
                    MaterialPropertyBlock block = part.SlotBlocks[i];
                    target.SetPropertyBlock(white || block.isEmpty ? null : block, i);
                }
            }
        }

        public void Stop()
        {
            SetWhite(false);
            activeParts.Clear();
            remaining = 0f;
            elapsed = 0f;
        }

        internal bool TryGetStoredRendererBlock(Renderer target, out MaterialPropertyBlock block, out bool white)
        {
            foreach (FlashPart part in activeParts)
            {
                if (part.Renderer != target)
                    continue;

                block = part.RendererBlock;
                white = showingWhite;
                return true;
            }

            block = null;
            white = false;
            return false;
        }

        private void OnDisable() => Stop();
    }
}
