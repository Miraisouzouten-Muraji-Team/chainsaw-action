using System.Collections.Generic;
using Project.Rendering.Pixel;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 回転を終えた見た目と反転後の見た目で、構えに戻る同じボーン姿勢を描画する。
    /// </summary>
    internal sealed class BossFacingSettle
    {
        private static readonly int Cut = Shader.PropertyToID("_BossTurnCut");
        private static readonly int Incoming = Shader.PropertyToID("_BossTurnIncoming");
        private static readonly int Span = Shader.PropertyToID("_BossTurnSpan");
        private const string LitShader = "Universal Render Pipeline/Lit";

        private readonly Transform sourceRoot;
        private readonly Transform outgoingRoot;
        private readonly Dictionary<Transform, Transform> pose = new();
        private readonly Dictionary<Material, (Material outgoing, Material incoming)> materials = new();
        private readonly List<(
            Renderer source, Renderer outgoing, Material[] original, Material[] temporary,
            ShadowCastingMode shadows)> renderers = new();

        internal BossFacingSettle(Transform sourceRoot, Shader shader)
        {
            this.sourceRoot = sourceRoot;
            outgoingRoot = new GameObject("Boss Turn Outgoing Visual").transform;
            outgoingRoot.gameObject.SetActive(false);
            outgoingRoot.SetParent(sourceRoot.parent, false);
            CopyPose(sourceRoot, outgoingRoot);

            Bounds bounds = new Bounds(sourceRoot.position, Vector3.zero);
            var properties = new MaterialPropertyBlock();
            foreach (Renderer source in sourceRoot.GetComponentsInChildren<Renderer>())
            {
                Material[] original = source.sharedMaterials;
                if (!source.enabled || source.forceRenderingOff || !CanBlend(original))
                    continue;

                Renderer outgoing;
                switch (source)
                {
                    case SkinnedMeshRenderer skin when skin.sharedMesh != null:
                        var copy = CopyTransform(skin.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
                        Transform[] bones = skin.bones;
                        for (int i = 0; i < bones.Length; i++)
                            bones[i] = CopyTransform(bones[i]);
                        copy.bones = bones;
                        copy.rootBone = CopyTransform(skin.rootBone);
                        copy.sharedMesh = skin.sharedMesh;
                        copy.localBounds = skin.localBounds;
                        copy.quality = skin.quality;
                        for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
                            copy.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
                        outgoing = copy;
                        break;
                    case MeshRenderer mesh when mesh.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null:
                        GameObject replica = CopyTransform(mesh.transform).gameObject;
                        replica.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                        outgoing = replica.AddComponent<MeshRenderer>();
                        break;
                    default:
                        continue;
                }

                outgoing.gameObject.layer = source.gameObject.layer;
                outgoing.renderingLayerMask = source.renderingLayerMask;
                outgoing.lightProbeUsage = source.lightProbeUsage;
                outgoing.reflectionProbeUsage = source.reflectionProbeUsage;
                outgoing.receiveShadows = source.receiveShadows;
                outgoing.probeAnchor = source.probeAnchor;

                var outgoingMaterials = new Material[original.Length];
                var incomingMaterials = new Material[original.Length];
                for (int i = 0; i < original.Length; i++)
                {
                    Material material = original[i];
                    if (!materials.TryGetValue(material, out var pair))
                    {
                        pair = (CreateMaterial(material, shader, false), CreateMaterial(material, shader, true));
                        materials.Add(material, pair);
                    }
                    outgoingMaterials[i] = pair.outgoing;
                    incomingMaterials[i] = pair.incoming;
                }
                outgoing.sharedMaterials = outgoingMaterials;
                source.GetPropertyBlock(properties);
                outgoing.SetPropertyBlock(properties);
                for (int i = 0; i < original.Length; i++)
                {
                    source.GetPropertyBlock(properties, i);
                    outgoing.SetPropertyBlock(properties, i);
                }

                renderers.Add((source, outgoing, original, incomingMaterials, source.shadowCastingMode));
                source.sharedMaterials = incomingMaterials;
                bounds.Encapsulate(source.bounds);
            }
            Vector3 center = bounds.center;
            var span = new Vector4(center.x, center.z, bounds.min.y - .1f, bounds.max.y + .1f);
            foreach (var (outgoing, incoming) in materials.Values)
            {
                outgoing.SetVector(Span, span);
                incoming.SetVector(Span, span);
            }
            Present(0f);
            outgoingRoot.gameObject.SetActive(true);
            PixelRenderLayerManager.NotifyHierarchyChanged(outgoingRoot);
        }

        internal void Present(float progress)
        {
            foreach (var (source, copy) in pose)
            {
                if (source != null)
                    CopyPose(source, copy);
            }
            foreach (var (source, outgoing, _, _, shadows) in renderers)
            {
                if (source == null)
                {
                    outgoing.enabled = false;
                    continue;
                }

                outgoing.enabled = source.enabled && source.gameObject.activeInHierarchy && !source.forceRenderingOff
                    && source.transform.IsChildOf(sourceRoot);
                outgoing.shadowCastingMode = progress < .5f ? shadows : ShadowCastingMode.Off;
                source.shadowCastingMode = progress < .5f ? ShadowCastingMode.Off : shadows;
            }
            foreach (var (outgoing, incoming) in materials.Values)
            {
                outgoing.SetFloat(Cut, progress);
                incoming.SetFloat(Cut, progress);
            }
        }

        internal void Release()
        {
            outgoingRoot.gameObject.SetActive(false);
            foreach (var (source, _, original, temporary, shadows) in renderers)
            {
                if (source == null)
                    continue;

                // 手渡し中に他の演出で差し替えられたマテリアルは維持する。
                Material[] current = source.sharedMaterials;
                bool restore = false;
                for (int i = 0; i < current.Length && i < temporary.Length; i++)
                {
                    if (current[i] != temporary[i])
                        continue;
                    current[i] = original[i];
                    restore = true;
                }
                if (restore)
                    source.sharedMaterials = current;
                source.shadowCastingMode = shadows;
            }
            foreach (var (outgoing, incoming) in materials.Values)
            {
                Object.Destroy(outgoing);
                Object.Destroy(incoming);
            }
            Object.Destroy(outgoingRoot.gameObject);
        }

        private Transform CopyTransform(Transform source)
        {
            if (source == null)
                return null;
            if (source == sourceRoot)
                return outgoingRoot;
            if (pose.TryGetValue(source, out Transform copy))
                return copy;
            if (!source.IsChildOf(sourceRoot))
                return null;

            copy = new GameObject(source.name).transform;
            copy.SetParent(CopyTransform(source.parent), false);
            CopyPose(source, copy);
            pose.Add(source, copy);
            return copy;
        }

        private static void CopyPose(Transform source, Transform copy)
        {
            copy.SetLocalPositionAndRotation(source.localPosition, source.localRotation);
            copy.localScale = source.localScale;
        }

        private static bool CanBlend(Material[] original)
        {
            if (original.Length == 0)
                return false;
            foreach (Material material in original)
            {
                if (material == null || material.shader.name != LitShader || material.GetFloat("_Surface") != 0f)
                    return false;
            }
            return true;
        }

        private static Material CreateMaterial(Material source, Shader shader, bool incoming)
        {
            var material = new Material(shader);
            material.CopyPropertiesFromMaterial(source);
            material.SetFloat(Incoming, incoming ? 1f : 0f);
            return material;
        }
    }
}
