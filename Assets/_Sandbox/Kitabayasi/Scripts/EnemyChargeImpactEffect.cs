using UnityEngine;

/// <summary>突進で命中した面の位置に、方向を合わせた単発エフェクトを生成する。</summary>
internal static class EnemyChargeImpactEffect
{
    private const float DIRECTION_EPSILON = 0.001f;

    internal static void Spawn(
        GameObject prefab,
        float lifetime,
        Vector3 point,
        Vector3 contactNormal,
        Vector2 approach,
        bool facingRight)
    {
        Vector3 outward = new Vector3(contactNormal.x, contactNormal.y, 0f);
        if (Vector3.Dot(outward, (Vector3)approach) >= -DIRECTION_EPSILON)
        {
            outward = -approach;
        }

        // 飛散するローカル-XをXY平面上で接触面の外へ向ける。Z成分で演出を横倒しにしない。
        Vector3 forward = facingRight ? Vector3.forward : Vector3.back;
        Quaternion rotation = Quaternion.LookRotation(forward, Vector3.Cross(outward, forward));

        GameObject effect = UnityEngine.Object.Instantiate(prefab, point, rotation);

        if (facingRight)
        {
            MirrorCollisionEffectBillboards(effect);
        }

        UnityEngine.Object.Destroy(effect, Mathf.Max(0.01f, lifetime));
    }

    private static void MirrorCollisionEffectBillboards(GameObject effect)
    {
        foreach (ParticleSystem particles in effect.GetComponentsInChildren<ParticleSystem>(true))
        {
            if (!particles.TryGetComponent(out ParticleSystemRenderer renderer) ||
                (renderer.alignment != ParticleSystemRenderSpace.View &&
                 renderer.alignment != ParticleSystemRenderSpace.Facing) ||
                (renderer.renderMode != ParticleSystemRenderMode.Billboard &&
                 renderer.renderMode != ParticleSystemRenderMode.Stretch))
            {
                continue;
            }

            // カメラ向きの絵柄と粒子の傾きは、放出方向の回転とは別に反転する。
            var main = particles.main;
            bool restart = particles.isPlaying;
            ParticleSystemStopAction stopAction = main.stopAction;
            if (restart)
            {
                main.stopAction = ParticleSystemStopAction.None;
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            Vector3 flip = renderer.flip;
            flip.x = 1f - flip.x;
            renderer.flip = flip;
            main.startRotation = NegateParticleCurve(main.startRotation);

            var rotationOverLifetime = particles.rotationOverLifetime;
            if (rotationOverLifetime.enabled)
            {
                rotationOverLifetime.z = NegateParticleCurve(rotationOverLifetime.z);
            }

            if (restart)
            {
                particles.Play(false);
                main.stopAction = stopAction;
            }
        }
    }

    private static ParticleSystem.MinMaxCurve NegateParticleCurve(ParticleSystem.MinMaxCurve curve)
    {
        if (curve.mode == ParticleSystemCurveMode.Constant)
        {
            return new ParticleSystem.MinMaxCurve(-curve.constant);
        }

        if (curve.mode == ParticleSystemCurveMode.TwoConstants)
        {
            return new ParticleSystem.MinMaxCurve(-curve.constantMax, -curve.constantMin);
        }

        curve.curveMultiplier *= -1f;
        return curve;
    }
}
