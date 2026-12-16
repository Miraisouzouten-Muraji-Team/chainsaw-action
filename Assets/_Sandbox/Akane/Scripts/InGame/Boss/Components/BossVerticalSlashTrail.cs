using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.InGame.Boss
{
    [DefaultExecutionOrder(110)]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class BossVerticalSlashTrail : MonoBehaviour
    {
        private const int MaxSamples = 48;
        private const int VerticesPerSample = 3;
        private readonly List<(Vector3 Base, Vector3 Tip, float Time)> samples = new(MaxSamples);
        private readonly List<Vector3> vertices = new(MaxSamples * VerticesPerSample);
        private readonly List<Color32> colors = new(MaxSamples * VerticesPerSample);
        private readonly List<Vector2> uv = new(MaxSamples * VerticesPerSample);
        private readonly List<int> indices = new((MaxSamples - 1) * 12);

        private Mesh mesh;
        private MeshRenderer meshRenderer;
        private Transform blade;
        private float lifetime;
        private bool finishAfterSample;

        private void Awake()
        {
            mesh = new Mesh { name = "Boss Vertical Slash Trail" };
            mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = mesh;
            meshRenderer = GetComponent<MeshRenderer>();
            meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
            meshRenderer.receiveShadows = false;
        }

        internal void Begin(Transform blade, Material material, float lifetime)
        {
            Clear();
            this.blade = blade;
            this.lifetime = Mathf.Max(0.01f, lifetime);
            meshRenderer.sharedMaterial = material;
            CaptureBlade(Time.time);
            enabled = true;
        }

        // イベント受信後、Animatorが最後に確定した刃の位置まで含める。
        internal void Finish() => finishAfterSample = true;

        internal void Clear()
        {
            blade = null;
            finishAfterSample = false;
            samples.Clear();
            mesh.Clear();
            enabled = false;
        }

        private void LateUpdate()
        {
            float now = Time.time;
            while (samples.Count > 0 && now - samples[0].Time >= lifetime)
                samples.RemoveAt(0);

            if (blade != null)
                CaptureBlade(now);
            if (finishAfterSample)
            {
                blade = null;
                finishAfterSample = false;
            }

            if (blade == null && samples.Count == 0)
            {
                Clear();
                return;
            }

            RebuildMesh(now);
        }

        private void CaptureBlade(float now)
        {
            Vector3 bladeBase = blade.TransformPoint(Vector3.left * 0.5f);
            Vector3 bladeTip = blade.TransformPoint(Vector3.right * 0.5f);
            if (samples.Count > 0)
            {
                var previous = samples[^1];
                if ((previous.Base - bladeBase).sqrMagnitude + (previous.Tip - bladeTip).sqrMagnitude < 0.000001f)
                    return;
            }

            if (samples.Count == MaxSamples)
                samples.RemoveAt(0);
            samples.Add((bladeBase, bladeTip, now));
        }

        private void RebuildMesh(float now)
        {
            vertices.Clear();
            colors.Clear();
            uv.Clear();
            indices.Clear();

            for (int i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                float age = Mathf.Clamp01((now - sample.Time) / lifetime);
                byte alpha = (byte)Mathf.RoundToInt(230f * (1f - age) * (1f - age));
                int row = vertices.Count;
                vertices.Add(transform.InverseTransformPoint(sample.Base));
                vertices.Add(transform.InverseTransformPoint(Vector3.Lerp(sample.Base, sample.Tip, 0.65f)));
                vertices.Add(transform.InverseTransformPoint(sample.Tip));
                colors.Add(new Color32(51, 232, 221, 0));
                colors.Add(new Color32(161, 255, 248, alpha));
                colors.Add(new Color32(232, 255, 255, (byte)(alpha / 2)));
                uv.Add(new Vector2(0f, age));
                uv.Add(new Vector2(0.65f, age));
                uv.Add(new Vector2(1f, age));

                if (i > 0)
                {
                    AppendStrip(row);
                    AppendStrip(row + 1);
                }
            }

            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(indices, 0);
        }

        private void AppendStrip(int start)
        {
            int previous = start - VerticesPerSample;
            indices.Add(previous);
            indices.Add(previous + 1);
            indices.Add(start);
            indices.Add(start);
            indices.Add(previous + 1);
            indices.Add(start + 1);
        }

        private void OnDestroy() => Destroy(mesh);
    }
}
