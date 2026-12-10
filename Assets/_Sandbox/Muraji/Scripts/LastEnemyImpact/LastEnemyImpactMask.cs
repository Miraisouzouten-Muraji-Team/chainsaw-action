using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// キャラクターとエフェクトの可視領域だけを単色マスクとして描画する。
internal static class LastEnemyImpactMask
{
    private const float FIRST_SLASH_PROGRESS = 0.075f;
    private const string BARRIER_SHADER_NAME = "Shader Graphs/SG_Barrier";

    private static readonly int BASE_MAP = Shader.PropertyToID("_BaseMap");
    private static readonly int MAIN_TEX = Shader.PropertyToID("_MainTex");
    private static readonly int BASE_COLOR = Shader.PropertyToID("_BaseColor");
    private static readonly int TINT_COLOR = Shader.PropertyToID("_TintColor");
    private static readonly int COLOR = Shader.PropertyToID("_Color");
    private static readonly int ALPHA_CLIP = Shader.PropertyToID("_AlphaClip");
    private static readonly int CUTOFF = Shader.PropertyToID("_Cutoff");
    private static readonly int DST_BLEND = Shader.PropertyToID("_DstBlend");
    private static readonly int BLEND_DST = Shader.PropertyToID("_BlendDst");
    private static readonly int PROGRESS = Shader.PropertyToID("_Progress");
    private static readonly int EDGE_SOFTNESS = Shader.PropertyToID("_EdgeSoftness");
    private static readonly int TRAIL_LENGTH = Shader.PropertyToID("_TrailLength");
    private static readonly int GLOBAL_ALPHA = Shader.PropertyToID("_GlobalAlpha");

    // 致死打の姿勢・材質・レイヤーを保存し、敵が非表示になっても同じ位置へ描けるようにする。
    internal sealed class Pose : System.IDisposable
    {
        internal readonly List<Part> parts = new();
        private readonly List<Mesh> ownedMeshes = new();

        // 敵の描画形状をワールド変換と共に保存する。共有メッシュは複製しない。
        internal void Capture(Renderer renderer, Camera camera, Shader shader, float threshold)
        {
            if (!CanCapture(renderer, camera)) return;
            Matrix4x4 model = renderer.localToWorldMatrix;
            Mesh mesh;
            Bounds bounds = renderer.bounds;
            bool effect = IsEffect(renderer);
            if (effect)
            {
                mesh = BakeEffectMesh(renderer, camera, ownedMeshes, out model, out bounds);
            }
            else if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh != null)
            {
                mesh = new Mesh();
                ownedMeshes.Add(mesh);
                skin.BakeMesh(mesh, false);
                model = skin.transform.localToWorldMatrix;
            }
            else if (renderer is SpriteRenderer sprite && sprite.sprite != null)
            {
                Sprite source = sprite.sprite;
                mesh = new Mesh();
                ownedMeshes.Add(mesh);
                var points = System.Array.ConvertAll(source.vertices, v =>
                    new Vector3(sprite.flipX ? -v.x : v.x, sprite.flipY ? -v.y : v.y, 0));
                mesh.vertices = points;
                mesh.uv = source.uv;
                mesh.triangles = System.Array.ConvertAll(source.triangles, i => (int)i);
            }
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter))
            {
                mesh = filter.sharedMesh;
            }
            else return;
            if (mesh == null) return;
            Material[] sources = renderer.sharedMaterials;
            var overrides = new MaterialPropertyBlock();
            for (int sub = 0; sub < mesh.subMeshCount && sources.Length > 0; sub++)
            {
                int index = Mathf.Min(sub, sources.Length - 1);
                Material material = ReadMask(renderer, sources[index], index, overrides, shader, threshold,
                    bounds, effect, false, effect ? mesh : null);
                if (material == null) continue;
                parts.Add(new Part
                {
                    mesh = mesh,
                    material = material,
                    model = model,
                    bounds = bounds,
                    sub = sub,
                    layer = renderer.gameObject.layer,
                    renderingLayers = CaptureLayers(renderer, sources[index]),
                    effect = effect
                });
            }
        }

        // 捕捉した姿勢専用のマテリアルとベイクメッシュを解放する。
        public void Dispose()
        {
            foreach (Part part in parts) Object.Destroy(part.material);
            foreach (Mesh mesh in ownedMeshes) Object.Destroy(mesh);
            parts.Clear();
            ownedMeshes.Clear();
        }
    }

    internal struct Part
    {
        internal Mesh mesh;
        internal Material material;
        internal Matrix4x4 model;
        internal Bounds bounds;
        internal int sub, layer;
        internal uint renderingLayers;
        internal bool effect;
    }

    // 粒子・線・軌跡をエフェクトとして扱う。
    internal static bool IsEffect(Renderer renderer) =>
        renderer is ParticleSystemRenderer || renderer is TrailRenderer || renderer is LineRenderer;

    // 確定したカメラから、このコマの対象と保存済みの敵の姿勢を同じ投影で描く。
    internal static void Draw(Dictionary<Renderer, LastEnemyImpactDisplay.Subjects> live, Pose victim,
        LastEnemyImpactDisplay.Step step, RenderTexture target, Camera camera, uint groupBits, uint pixelBits,
        Shader shader, float threshold, float maxSpan, HashSet<ParticleSystemRenderer> primedEffects)
    {
        var meshes = new List<Mesh>();
        var materials = new List<Material>();
        var overrides = new MaterialPropertyBlock();
        var planes = GeometryUtility.CalculateFrustumPlanes(camera);
        Matrix4x4 vp = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;
        using var commands = new CommandBuffer { name = "Last Enemy Impact" };
        List<(Renderer renderer, Material material, int pass)> domes = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            commands.SetRenderTarget(target);
            commands.SetViewport(new Rect(0, 0, target.width, target.height));
            commands.ClearRenderTarget(false, true, Color.black);
            foreach (Part part in victim.parts)
            {
                var group = part.effect ? LastEnemyImpactDisplay.Subjects.Effects : LastEnemyImpactDisplay.Subjects.Enemies;
                if (part.mesh == null || !step.Includes(group, part.layer) || (camera.cullingMask & (1 << part.layer)) == 0 ||
                    !MatchesView(part.renderingLayers, groupBits, pixelBits) ||
                    !GeometryUtility.TestPlanesAABB(planes, part.bounds) ||
                    (part.effect && !FitsEffectViewport(part.bounds, vp, maxSpan))) continue;
                part.material.SetMatrix("_ImpactVP", vp);
                commands.DrawMesh(part.mesh, part.model, part.material, part.sub, 0);
            }
            foreach (var entry in live)
            {
                Renderer renderer = entry.Key;
                if (!CanCapture(renderer, camera) || !step.Includes(entry.Value, renderer.gameObject.layer)) continue;
                bool effectMesh = IsEffect(renderer);
                bool effect = (entry.Value & LastEnemyImpactDisplay.Subjects.Effects) != 0;
                Bounds bounds = renderer.bounds;
                Material[] sources = renderer.sharedMaterials;
                if (sources.Length == 0) continue;
                bool inView = false;
                foreach (Material source in sources)
                    if (MatchesView(CaptureLayers(renderer, source), groupBits, pixelBits)) { inView = true; break; }
                if (!inView) continue;
                // ボス爆発は球のUVと追加頂点ストリームで半球を作る。元の描画パスに渡す。
                if (effect && sources.Length == 1 && renderer is ParticleSystemRenderer &&
                    TryGetDomePass(sources[0], out int pass))
                {
                    domes ??= new();
                    domes.Add((renderer, sources[0], pass));
                    continue;
                }
                Matrix4x4 model = Matrix4x4.identity;
                Mesh baked = effectMesh ? BakeEffectMesh(renderer, camera, meshes, out model, out bounds) : null;
                if (effectMesh && baked == null) continue;
                if (!GeometryUtility.TestPlanesAABB(planes, bounds) ||
                    (effect && !FitsEffectViewport(bounds, vp, maxSpan))) continue;
                int count = baked != null ? baked.subMeshCount : GetSubMeshCount(renderer);
                for (int sub = 0; sub < count; sub++)
                {
                    int index = Mathf.Min(sub, sources.Length - 1);
                    if (!MatchesView(CaptureLayers(renderer, sources[index]), groupBits, pixelBits)) continue;
                    bool primed = Time.timeScale <= 0f && renderer is ParticleSystemRenderer ps && primedEffects.Contains(ps);
                    Material mask = ReadMask(renderer, sources[index], index, overrides, shader, threshold,
                        bounds, effect, primed, baked);
                    if (mask == null) continue;
                    materials.Add(mask);
                    mask.SetMatrix("_ImpactVP", vp);
                    if (baked == null) commands.DrawRenderer(renderer, mask, sub, 0);
                    else commands.DrawMesh(baked, model, mask, sub, 0);
                }
            }
            Graphics.ExecuteCommandBuffer(commands);
            if (domes != null) CompositeDomes(domes, target, camera, shader, threshold);
        }
        finally
        {
            RenderTexture.active = previous;
            foreach (Mesh mesh in meshes) Object.Destroy(mesh);
            foreach (Material material in materials) Object.Destroy(material);
        }
    }

    // 対象のShader Graphから、通常描画で色と透明度を出力するパスを探す。
    private static bool TryGetDomePass(Material material, out int pass)
    {
        pass = -1;
        if (material == null) return false;
        Shader graph = material.shader;
        if (graph.name != "Shader Graphs/SG_ColorDome" && graph.name != "Shader Graphs/SG_ExplosionDome") return false;
        var lightMode = new ShaderTagId("LightMode");
        for (int i = 0; i < material.passCount; i++)
        {
            string mode = graph.FindPassTagValue(i, lightMode).name;
            if (mode != "UniversalForward" && mode != "UniversalForwardOnly" && mode != "SRPDefaultUnlit" &&
                !(string.IsNullOrEmpty(mode) && material.GetPassName(i) == "Pass")) continue;
            pass = i;
            return true;
        }
        // URP Unlit GraphではフォワードパスにLightModeを付けないバージョンもある。
        pass = material.FindPass("Universal Forward");
        if (pass < 0) pass = material.FindPass("Pass");
        return pass >= 0;
    }

    // 実際の粒子Rendererを黒地に描き、見えている画素だけを元のマスクへ足す。
    private static void CompositeDomes(List<(Renderer renderer, Material material, int pass)> domes,
        RenderTexture target, Camera camera, Shader shader, float threshold)
    {
        RenderTexture color = RenderTexture.GetTemporary(target.width, target.height, 24, RenderTextureFormat.ARGB32);
        RenderTexture combined = RenderTexture.GetTemporary(target.descriptor);
        var merge = new Material(shader);
        using var commands = new CommandBuffer { name = "Impact dome coverage" };
        int cameraPosition = Shader.PropertyToID("_WorldSpaceCameraPos");
        Vector4 previousPosition = Shader.GetGlobalVector(cameraPosition);
        GL.PushMatrix();
        try
        {
            commands.SetRenderTarget(color);
            commands.SetViewport(new Rect(0, 0, target.width, target.height));
            commands.ClearRenderTarget(true, true, Color.clear);
            commands.SetViewProjectionMatrices(camera.worldToCameraMatrix, camera.projectionMatrix);
            commands.SetGlobalVector(cameraPosition, camera.transform.position);
            foreach (var dome in domes) commands.DrawRenderer(dome.renderer, dome.material, 0, dome.pass);
            commands.SetGlobalVector(cameraPosition, previousPosition);
            Graphics.ExecuteCommandBuffer(commands);
            merge.SetTexture("_DomeColor", color);
            merge.SetFloat("_ImpactAlphaCutoff", Mathf.Max(1f / 255f, threshold));
            Graphics.Blit(target, combined, merge, merge.FindPass("DomeCoverage"));
            Graphics.Blit(combined, target);
        }
        finally
        {
            GL.PopMatrix();
            RenderTexture.ReleaseTemporary(combined);
            RenderTexture.ReleaseTemporary(color);
            Object.Destroy(merge);
        }
    }

    // ピクセル合成後に通常カメラで描く透明材質は、メイン画面の解像度に揃える。
    private static uint CaptureLayers(Renderer renderer, Material source) =>
        source != null && source.renderQueue <= (int)RenderQueue.GeometryLast ? renderer.renderingLayerMask : 0u;

    // Pixel Rendering対象は対応する撮影カメラへ、それ以外はメインカメラへ送る。
    private static bool MatchesView(uint layers, uint groupBits, uint pixelBits) =>
        groupBits == 0 ? (layers & pixelBits) == 0 : (layers & groupBits) != 0;

    // Rendererとサブメッシュ別の材質情報をマスクへ写す。
    private static Material ReadMask(Renderer renderer, Material source, int index, MaterialPropertyBlock overrides,
        Shader shader, float threshold, Bounds bounds, bool effect, bool primed, Mesh baked)
    {
        // バリアはインパクトフレームのマスクに含めず、材質のテクスチャを読む前に除外する。
        if (source != null && source.shader != null && source.shader.name == BARRIER_SHADER_NAME)
            return null;

        renderer.GetPropertyBlock(overrides, index);
        if (overrides.isEmpty) renderer.GetPropertyBlock(overrides);
        bool particleMesh = renderer is ParticleSystemRenderer ps && ps.renderMode == ParticleSystemRenderMode.Mesh;
        Material mask = CreateMask(source, overrides, renderer as SpriteRenderer, shader, threshold, effect, particleMesh, primed);
        if (mask == null) return null;
        bounds.Expand(Mathf.Max(0.1f, bounds.extents.magnitude * 0.1f));
        mask.SetVector("_ImpactBoundsMin", bounds.min);
        mask.SetVector("_ImpactBoundsMax", bounds.max);
        if (baked != null) mask.SetFloat("_ImpactVertexAlpha", baked.HasVertexAttribute(VertexAttribute.Color) ? 1f : 0f);
        return mask;
    }

    // 通常カメラから見えないRendererと、影だけを描くRendererを外す。
    private static bool CanCapture(Renderer renderer, Camera camera)
    {
        return renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy &&
               !renderer.forceRenderingOff && renderer.shadowCastingMode != ShadowCastingMode.ShadowsOnly &&
               (camera.cullingMask & (1 << renderer.gameObject.layer)) != 0;
    }

    // 実際のキャラクター用Rendererが描くサブメッシュ数を取得する。
    private static int GetSubMeshCount(Renderer renderer)
    {
        if (renderer is SpriteRenderer sprite) return sprite.sprite != null ? 1 : 0;
        if (renderer is SkinnedMeshRenderer skin)
            return skin.sharedMesh != null ? skin.sharedMesh.subMeshCount : 0;
        if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter))
            return filter.sharedMesh != null ? filter.sharedMesh.subMeshCount : 0;
        return 0;
    }

    // エフェクトの投影範囲が、このシーンの設定で指定された大きさに収まるか確認する。
    private static bool FitsEffectViewport(Bounds bounds, Matrix4x4 viewProjection, float maxEffectViewportSpan)
    {
        Vector2 min = Vector2.one * float.PositiveInfinity;
        Vector2 max = Vector2.one * float.NegativeInfinity;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector4 clip = viewProjection * new Vector4((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                (corner & 2) == 0 ? bounds.min.y : bounds.max.y,
                (corner & 4) == 0 ? bounds.min.z : bounds.max.z, 1f);
            if (clip.w <= 0.0001f) return false;
            Vector2 ndc = new Vector2(clip.x, clip.y) / clip.w;
            min = Vector2.Min(min, ndc);
            max = Vector2.Max(max, ndc);
        }

        Vector2 viewportSpan = (max - min) * 0.5f;
        return viewportSpan.x <= maxEffectViewportSpan && viewportSpan.y <= maxEffectViewportSpan;
    }

    // パーティクルと軌跡は、命中したコマの形をメッシュに焼いて描画する。
    private static Mesh BakeEffectMesh(Renderer renderer, Camera camera, List<Mesh> meshes, out Matrix4x4 model,
        out Bounds bounds)
    {
        model = Matrix4x4.identity;
        bounds = default;
        var mesh = new Mesh();
        meshes.Add(mesh);
        if (renderer is ParticleSystemRenderer particles)
        {
            if (particles.renderMode == ParticleSystemRenderMode.None ||
                !particles.TryGetComponent(out ParticleSystem system) || system.particleCount == 0) return null;
            particles.BakeMesh(mesh, camera, ParticleSystemBakeMeshOptions.BakePosition |
                ParticleSystemBakeMeshOptions.BakeRotationAndScale);
        }
        else if (renderer is LineRenderer line)
        {
            if (line.positionCount < 2) return null;
            line.BakeMesh(mesh, camera, false);
            if (!line.useWorldSpace) model = renderer.transform.localToWorldMatrix;
        }
        else if (renderer is TrailRenderer trail)
        {
            if (trail.positionCount < 2) return null;
            trail.BakeMesh(mesh, camera, false);
        }

        if (mesh.vertexCount == 0) return null;
        mesh.RecalculateBounds();
        bounds = GetWorldBounds(mesh.bounds, model);
        Bounds visible = renderer.bounds;
        if (model == Matrix4x4.identity && visible.size.sqrMagnitude > 0.000001f)
        {
            // 原点基準で焼かれた形は、Unityの描画範囲と一致するときだけ移動分を補う。
            visible.Expand(Mathf.Max(0.2f, visible.extents.magnitude * 0.4f));
            Bounds shifted = bounds;
            shifted.center += renderer.transform.position;
            if (!visible.Intersects(bounds) && visible.Contains(shifted.min) && visible.Contains(shifted.max))
            {
                model = Matrix4x4.Translate(renderer.transform.position);
                bounds = shifted;
            }
        }
        // 生成直後はRenderer.boundsが更新前のことがある。焼いた頂点の範囲を最終判定に使う。
        return mesh;
    }

    // メッシュの範囲をワールド空間のバウンディングボックスに変換する。
    private static Bounds GetWorldBounds(Bounds baked, Matrix4x4 model)
    {
        if (model == Matrix4x4.identity) return baked;
        return GeometryUtility.CalculateBounds(new[]
        {
            baked.min, baked.max, new Vector3(baked.min.x, baked.min.y, baked.max.z),
            new Vector3(baked.min.x, baked.max.y, baked.min.z),
            new Vector3(baked.min.x, baked.max.y, baked.max.z),
            new Vector3(baked.max.x, baked.min.y, baked.min.z),
            new Vector3(baked.max.x, baked.min.y, baked.max.z),
            new Vector3(baked.max.x, baked.max.y, baked.min.z)
        }, model);
    }

    // 色はマスクで統一し、元のテクスチャやマテリアルからは輪郭を作る情報だけを取得する。
    private static Material CreateMask(Material source, MaterialPropertyBlock overrides, SpriteRenderer sprite,
        Shader shader, float opacityThreshold, bool effect, bool isParticleMesh, bool primed)
    {
        if (source == null) return null;
        int textureId = source.HasProperty(BASE_MAP) ? BASE_MAP : MAIN_TEX;
        Texture texture = ReadTexture(source, overrides, textureId);
        if ((texture == null || texture == Texture2D.whiteTexture) && textureId == BASE_MAP)
        {
            Texture mainTexture = ReadTexture(source, overrides, MAIN_TEX);
            if (mainTexture != null)
            {
                textureId = MAIN_TEX;
                texture = mainTexture;
            }
        }
        if (texture == null) texture = source.mainTexture;
        if (sprite != null) texture = sprite.sprite.texture;

        string renderType = source.GetTag("RenderType", false);
        bool alphaCutout = renderType == "TransparentCutout" || ReadFloat(source, overrides, ALPHA_CLIP) > 0.5f;
        bool transparent = effect || sprite != null || source.renderQueue >= (int)RenderQueue.Transparent || renderType == "Transparent";
        if (effect && !isParticleMesh && sprite == null && (texture == null || texture == Texture2D.whiteTexture)) return null;

        var mask = new Material(shader);
        mask.SetTexture("_ImpactTex", texture != null ? texture : Texture2D.whiteTexture);
        if (sprite == null && texture != null && source.HasProperty(textureId))
        {
            mask.SetTextureScale("_ImpactTex", source.GetTextureScale(textureId));
            mask.SetTextureOffset("_ImpactTex", source.GetTextureOffset(textureId));
        }
        float alphaCutoff = alphaCutout ? ReadFloat(source, overrides, CUTOFF, 0.5f) : 0f;
        if (transparent) alphaCutoff = Mathf.Max(alphaCutoff, opacityThreshold, 0.01f);
        mask.SetFloat("_ImpactAlphaCutoff", alphaCutoff);
        mask.SetFloat("_ImpactTintAlpha", transparent ? ReadTintAlpha(source, overrides) * (sprite != null ? sprite.color.a : 1f) : 1f);
        // 加算素材の黒い部分は、通常の描画でも画面に色を足さない。
        bool additive = transparent && (ReadFloat(source, overrides, DST_BLEND) == (float)BlendMode.One ||
            ReadFloat(source, overrides, BLEND_DST) == (float)BlendMode.One);
        mask.SetFloat("_ImpactAdditive", additive ? 1f : 0f);

        // SG_Slash_Revealの表示角度とフェードを保持する。
        if (source.HasProperty(PROGRESS) && source.HasProperty(TRAIL_LENGTH) &&
            source.HasProperty(EDGE_SOFTNESS) && source.HasProperty(GLOBAL_ALPHA))
        {
            mask.SetFloat("_ImpactUseReveal", 1f);
            float progress = ReadFloat(source, overrides, PROGRESS);
            // 放出だけが先行した斬撃では、停止中にまだ透明な始端・終端から最初の可視コマを得る。
            if (primed) progress = Mathf.Clamp(progress, FIRST_SLASH_PROGRESS, 1f - FIRST_SLASH_PROGRESS);
            mask.SetVector("_ImpactReveal", new Vector4(progress,
                ReadFloat(source, overrides, EDGE_SOFTNESS), ReadFloat(source, overrides, TRAIL_LENGTH),
                ReadFloat(source, overrides, GLOBAL_ALPHA)));
        }
        return mask;
    }

    // 半透明マテリアルの色設定からアルファだけを取得する。
    private static float ReadTintAlpha(Material source, MaterialPropertyBlock overrides)
    {
        int colorId = source.HasProperty(BASE_COLOR) ? BASE_COLOR : source.HasProperty(TINT_COLOR) ? TINT_COLOR : COLOR;
        if (overrides.HasColor(colorId)) return overrides.GetColor(colorId).a;
        return source.HasProperty(colorId) ? source.GetColor(colorId).a : 1f;
    }

    // テクスチャの上書きがあれば、マテリアルの値より優先する。
    private static Texture ReadTexture(Material source, MaterialPropertyBlock overrides, int property)
    {
        return overrides.HasTexture(property) ? overrides.GetTexture(property) :
            source.HasProperty(property) ? source.GetTexture(property) : null;
    }

    // エフェクトの進み具合など、命中時点で設定されている値を取得する。
    private static float ReadFloat(Material source, MaterialPropertyBlock overrides, int property, float fallback = 0f)
    {
        return overrides.HasFloat(property) ? overrides.GetFloat(property) :
            source.HasProperty(property) ? source.GetFloat(property) : fallback;
    }
}
