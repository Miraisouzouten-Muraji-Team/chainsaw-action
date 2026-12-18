using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>1台の平行投影カメラで、背景・前景の表示物だけを動かす。</summary>
[DefaultExecutionOrder(1000)]
[DisallowMultipleComponent]
public sealed class ParallaxLayerRig : MonoBehaviour
{
    [Serializable]
    public sealed class LayerSettings
    {
        [Tooltip("背景・前景の表示物をまとめた親。足場・敵・プレイヤーは含めません。")]
        public Transform root;
        [Tooltip("画面内で流れる量の倍率。0=画面に固定、1=通常の地形と同じ、1超=速く流れる。X/Y別に設定できます。")]
        public Vector2 scrollMultiplier = Vector2.one;
        [NonSerialized] internal Vector3 origin;
        [NonSerialized] internal Transform capturedRoot;
        [NonSerialized] internal Vector3 cameraOrigin;
        [NonSerialized] internal Vector3 cameraOriginForward;

        public LayerSettings(float amount)
        {
            scrollMultiplier = new Vector2(amount, amount);
        }
    }

    [Header("描画するカメラ（1台）")]
    [Tooltip("PlayerCameraのある平行投影カメラ。空欄なら同じGameObjectから取得します。")]
    [SerializeField] private Camera targetCamera;
    [Header("遠景：ほとんど流れない")]
    [SerializeField] private LayerSettings far = new LayerSettings(0.08f);
    [Tooltip("遠景の画像の端が画面内に入らないよう、遠景の位置だけを補正します。")]
    [SerializeField] private bool keepFarSpriteInView = true;
    [Header("中景：ゆっくり流れる")]
    [SerializeField] private LayerSettings middle = new LayerSettings(0.4f);
    [Header("前景：地形より速く流れる")]
    [SerializeField] private LayerSettings foreground = new LayerSettings(1.15f);

    private const float FarScreenMargin = 0.01f;
    private Camera capturedCamera;
    private bool initialized;
    private SpriteRenderer farSprite;
    private Vector3 farDesiredPosition;
    private bool farPositionReady;
    private bool farTooSmallWarning;

    private void OnEnable()
    {
        RenderPipelineManager.beginContextRendering += ClampFarBeforeRendering;
    }

    private void OnDisable()
    {
        RenderPipelineManager.beginContextRendering -= ClampFarBeforeRendering;
        farPositionReady = false;
    }

    // 表示物の配置を記録し、到着演出前の通常追従位置を背景の基準にする。
    private void Start()
    {
        Initialize();
    }

    private void LateUpdate()
    {
        farPositionReady = false;
        if (!initialized || capturedCamera != targetCamera
            || BindingChanged(far) || BindingChanged(middle) || BindingChanged(foreground))
        {
            if (!Initialize())
                return;
        }

        Transform cameraTransform = targetCamera.transform;
        Vector3 cameraPosition = cameraTransform.position;
        Vector3 cameraForward = cameraTransform.forward;

        // 奥の背景はカメラ回転による視線のずれも補正する。
        // 前景は地形との位置関係を優先し、従来どおり位置の差分だけを反映する。
        Apply(far, cameraPosition, cameraForward, true);
        Apply(middle, cameraPosition, cameraForward, true);
        Apply(foreground, cameraPosition, cameraForward, false);

        if (far != null && far.root != null)
        {
            // 端の補正を視差の基準へ書き戻さない。
            farDesiredPosition = far.root.position;
            farPositionReady = true;
            ClampFarToViewport();
        }
    }

    private bool Initialize()
    {
        if (targetCamera == null)
            targetCamera = GetComponent<Camera>();

        if (targetCamera == null || !targetCamera.orthographic)
        {
            Debug.LogError("ParallaxLayerRig: 平行投影のTarget Cameraを指定してください。", this);
            enabled = false;
            return false;
        }

        if (!ValidateRoot(far) || !ValidateRoot(middle) || !ValidateRoot(foreground)
            || !ValidatePair(far, middle) || !ValidatePair(far, foreground)
            || !ValidatePair(middle, foreground))
        {
            enabled = false;
            return false;
        }

        Vector3 cameraOrigin = targetCamera.transform.position;
        Vector3 cameraOriginForward = targetCamera.transform.forward;

        // StartはCameraSpawnController.Awakeより後なので、現在の位置は到着演出の開始点。
        // 初回だけPlayerCameraが保存した通常追従位置を使い、
        // シーンで配置した背景がカメラ演出終了後もずれないようにする。
        // 実行中の参照差し替えは従来どおり、その時点の位置から再開する。
        if (!initialized &&
            targetCamera.TryGetComponent(out PlayerCamera playerCamera) &&
            playerCamera.TryGetInitialFollowPose(out Vector3 followPosition, out Quaternion followRotation))
        {
            cameraOrigin = followPosition;
            cameraOriginForward = followRotation * Vector3.forward;
        }

        bool cameraChanged = !initialized || capturedCamera != targetCamera;

        // 中景を削除・差し替えても、遠景の補正済み座標を基準として再取得しない。
        // カメラの変更がなければ、差し替えたレイヤーだけ基準を更新する。
        if (cameraChanged || BindingChanged(far))
        {
            Capture(far, cameraOrigin, cameraOriginForward);
            CaptureFarSprite();
        }
        if (cameraChanged || BindingChanged(middle))
            Capture(middle, cameraOrigin, cameraOriginForward);
        if (cameraChanged || BindingChanged(foreground))
            Capture(foreground, cameraOrigin, cameraOriginForward);

        capturedCamera = targetCamera;
        initialized = true;
        return true;
    }

    private bool ValidateRoot(LayerSettings layer)
    {
        if (layer == null || layer.root == null)
            return true;

        Transform cameraTransform = targetCamera.transform;
        if (layer.root == cameraTransform || layer.root.IsChildOf(cameraTransform)
            || cameraTransform.IsChildOf(layer.root))
        {
            Debug.LogError("ParallaxLayerRig: Rootにはカメラ自身・親・子を登録せず、カメラと独立した背景用の親を登録してください。", this);
            return false;
        }
        return true;
    }

    private bool ValidatePair(LayerSettings a, LayerSettings b)
    {
        if (a == null || b == null || a.root == null || b.root == null)
            return true;

        if (a.root == b.root || a.root.IsChildOf(b.root) || b.root.IsChildOf(a.root))
        {
            Debug.LogError("ParallaxLayerRig: 各Rootは別々に指定し、互いに親子にせず兄弟として配置してください。", this);
            return false;
        }
        return true;
    }

    private static bool BindingChanged(LayerSettings layer)
    {
        return layer != null && layer.capturedRoot != layer.root;
    }

    private static void Capture(LayerSettings layer, Vector3 cameraOrigin, Vector3 cameraOriginForward)
    {
        if (layer == null)
            return;
        layer.capturedRoot = layer.root;
        layer.cameraOrigin = cameraOrigin;
        layer.cameraOriginForward = cameraOriginForward;
        if (layer.root != null)
            layer.origin = layer.root.position;
    }

    private static void Apply(LayerSettings layer, Vector3 cameraPosition,
        Vector3 cameraForward, bool compensateViewDirection)
    {
        if (layer == null || layer.root == null)
            return;

        Vector3 movement = cameraPosition - layer.cameraOrigin;
        // カメラが10、遠景が9.2動けば、画面内では左へ0.8だけ流れる。
        // 毎フレーム加算せず、初期位置から求める。往復や復活でも誤差が累積しない。
        Vector3 position = layer.origin;
        position.x += movement.x * (1f - Mathf.Max(0f, layer.scrollMultiplier.x));
        position.y += movement.y * (1f - Mathf.Max(0f, layer.scrollMultiplier.y));

        if (compensateViewDirection &&
            TryGetViewOffset(cameraPosition, cameraForward, layer.origin.z, out Vector3 viewOffset) &&
            TryGetViewOffset(layer.cameraOrigin, layer.cameraOriginForward,
                layer.origin.z, out Vector3 originViewOffset))
        {
            // 斜めを向いたカメラの中心線は、背景が遠いほどXY方向にずれる。
            // 背景の基準Z平面との交点の差で補正し、通常の視線では補正をゼロに戻す。
            // 深度・スケール・回転・視差倍率は変更しない。
            position.x += viewOffset.x - originViewOffset.x;
            position.y += viewOffset.y - originViewOffset.y;
        }

        layer.root.position = position;
    }

    // Farは画面全体を覆う1枚の画像を想定する。中景・前景の隙間には適用しない。
    // 子に1枚だけSpriteRendererがある構成にも対応する。複数の装飾付きRootは
    // 勝手に1枚を選択しない。
    private void CaptureFarSprite()
    {
        farSprite = null;
        farTooSmallWarning = false;
        if (far == null || far.root == null)
            return;

        if (far.root.TryGetComponent(out farSprite))
            return;

        SpriteRenderer[] sprites = far.root.GetComponentsInChildren<SpriteRenderer>(true);
        if (sprites.Length == 1)
            farSprite = sprites[0];
    }

    // カメラシェイクなどLateUpdate後の最終カメラ姿勢に対しても端を補正する。
    // URPのカリング前に行い、ピクセル描画用カメラと同じ範囲を使用する。
    private void ClampFarBeforeRendering(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (farPositionReady && targetCamera != null && capturedCamera == targetCamera &&
            cameras.Contains(targetCamera))
        {
            ClampFarToViewport();
        }
    }

    private void ClampFarToViewport()
    {
        if (!keepFarSpriteInView || !farPositionReady || far == null || far.root == null ||
            farSprite == null || !farSprite.enabled || !farSprite.gameObject.activeInHierarchy ||
            farSprite.sprite == null ||
            targetCamera == null || !targetCamera.orthographic)
            return;

        Transform root = far.root;
        Transform spriteTransform = farSprite.transform;
        if (spriteTransform != root && !spriteTransform.IsChildOf(root))
            return;

        // ゲームのXY平面に沿うスプライトのみを対象にし、Z方向の位置を変えない。
        Vector3 spriteX = spriteTransform.TransformVector(Vector3.right);
        Vector3 spriteY = spriteTransform.TransformVector(Vector3.up);
        if (spriteX.sqrMagnitude < 0.000001f || spriteY.sqrMagnitude < 0.000001f ||
            Mathf.Abs(spriteX.z) > spriteX.magnitude * 0.0001f ||
            Mathf.Abs(spriteY.z) > spriteY.magnitude * 0.0001f)
            return;

        Bounds bounds = farSprite.localBounds;
        if (bounds.size.x <= 0f || bounds.size.y <= 0f)
            return;

        // 現在の位置が既に補正済みでも、補正前の位置を仮定して計算する。
        // 描画のためにRootを一度戻す必要がなく、補正が累積することもない。
        Vector3 translationToDesired = farDesiredPosition - root.position;
        if (!TryGetViewportFootprint(spriteTransform, bounds.center.z, translationToDesired,
            out Vector2 viewMin, out Vector2 viewMax))
            return;

        float offsetX = GetCoverageOffset(viewMin.x, viewMax.x, bounds.min.x, bounds.max.x,
            out bool insufficientX);
        float offsetY = GetCoverageOffset(viewMin.y, viewMax.y, bounds.min.y, bounds.max.y,
            out bool insufficientY);

        if ((insufficientX || insufficientY) && !farTooSmallWarning)
        {
            farTooSmallWarning = true;
            Debug.LogWarning("ParallaxLayerRig: 遠景の画像がカメラの表示範囲より小さいため、" +
                "位置補正だけでは画面全体を覆えません。画像サイズは変更せず中央へ配置します。", this);
        }

        Vector3 offset = spriteTransform.TransformVector(new Vector3(offsetX, offsetY, 0f));
        offset.z = 0f;
        Vector3 position = farDesiredPosition + offset;
        if (root.position != position)
            root.position = position;
    }

    // 実際のカメラ投影から画面四隅のレイを取得し、SpriteRendererのローカル平面に投影する。
    // 解像度・アスペクト比・画角、到着演出中のカメラ回転にも対応する。
    private bool TryGetViewportFootprint(Transform spriteTransform, float planeZ,
        Vector3 translationToDesired, out Vector2 viewMin, out Vector2 viewMax)
    {
        viewMin = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        viewMax = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = 0; i < 4; i++)
        {
            Ray ray = targetCamera.ViewportPointToRay(new Vector3(i & 1, (i >> 1) & 1, 0f));
            Vector3 origin = spriteTransform.InverseTransformPoint(ray.origin - translationToDesired);
            Vector3 direction = spriteTransform.InverseTransformVector(ray.direction);
            if (Mathf.Abs(direction.z) <= direction.magnitude * 0.0001f)
                return false;

            float distance = (planeZ - origin.z) / direction.z;
            if (distance < 0f)
                return false;

            Vector3 point = origin + direction * distance;
            Vector2 xy = new Vector2(point.x, point.y);
            viewMin = Vector2.Min(viewMin, xy);
            viewMax = Vector2.Max(viewMax, xy);
        }
        return true;
    }

    // 移動可能な区間に0をClampし、見切れた軸を必要な距離だけ動かす。
    // 視差の移動を維持できる場所では補正しない。画像が小さい場合も拡大しない。
    private static float GetCoverageOffset(float viewMin, float viewMax, float imageMin,
        float imageMax, out bool insufficient)
    {
        float lower = viewMax - imageMax;
        float upper = viewMin - imageMin;
        insufficient = lower > upper;
        if (insufficient)
            return (lower + upper) * 0.5f;

        // ピクセル描画で端が1ピクセル露出しないよう、余裕がある場合だけ小さな余白を設ける。
        float margin = (viewMax - viewMin) * FarScreenMargin;
        if (lower + margin <= upper - margin)
        {
            lower += margin;
            upper -= margin;
        }
        return Mathf.Clamp(0f, lower, upper);
    }

    // 平行投影カメラの中心線が指定Z平面へ到達するまでのXY方向の差分を求める。
    private static bool TryGetViewOffset(Vector3 cameraPosition, Vector3 cameraForward,
        float layerZ, out Vector3 offset)
    {
        offset = Vector3.zero;
        // Z平面とほぼ平行な場合や背後を向く場合は、過大な移動を避ける。
        if (cameraForward.z <= 0.1f)
            return false;

        offset = cameraForward * ((layerZ - cameraPosition.z) / cameraForward.z);
        return true;
    }
}
