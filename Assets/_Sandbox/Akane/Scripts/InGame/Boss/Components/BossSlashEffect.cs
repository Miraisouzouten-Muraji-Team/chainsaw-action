using UnityEngine;

namespace Project.InGame.Boss
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ParticleSystem))]
    public sealed class BossSlashEffect : MonoBehaviour
    {
        private static readonly int Progress = Shader.PropertyToID("_Progress");
        private static readonly int GlobalAlpha = Shader.PropertyToID("_GlobalAlpha");

        [SerializeField, Min(0.01f)] private float duration = 0.25f;

        private ParticleSystemRenderer particleRenderer;
        private MaterialPropertyBlock properties;
        private float elapsed;

        private void Start() => BeginEmission();

        private void BeginEmission()
        {
            particleRenderer = GetComponent<ParticleSystemRenderer>();
            properties = new MaterialPropertyBlock();
            particleRenderer.GetPropertyBlock(properties);
            properties.SetFloat(GlobalAlpha, 1f);
            SetProgress(0f);

            var particles = GetComponent<ParticleSystem>();
            particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            particles.Emit(1);
        }

        private void Update()
        {
            elapsed += Time.deltaTime;
            float progress = Mathf.Clamp01(elapsed / Mathf.Max(0.01f, duration));
            SetProgress(progress);
            if (progress >= 1f)
                enabled = false;
        }

#if UNITY_EDITOR
        public void SamplePreview(float seconds, bool restart)
        {
            if (restart || properties == null)
                BeginEmission();

            SetProgress(Mathf.Clamp01(seconds / Mathf.Max(0.01f, duration)));
        }
#endif

        private void SetProgress(float progress)
        {
            properties.SetFloat(Progress, progress);
            particleRenderer.SetPropertyBlock(properties);
        }
    }
}
