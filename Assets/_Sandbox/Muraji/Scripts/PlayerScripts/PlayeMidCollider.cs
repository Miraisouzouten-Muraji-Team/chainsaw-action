using System.Collections.Generic;
using UnityEngine;

// Controllerと同じGameObjectに配置する。
// 衝突情報はControllerから受け取る。
public class PlayeMidCollider : MonoBehaviour
{
    private const int BLOCK_LEFT = 1;
    private const int BLOCK_RIGHT = 2;

    [Tooltip("移動を止める地形のレイヤー。Nothingなら食い込み判定の地形設定を使用します。敵は含めないでください。")]
    [SerializeField]
    private LayerMask wallLayers;

    [Tooltip("Controllerがない場合の予備設定です。Controllerがある場合はPlayerParameterの地面判定値を使用します。")]
    [SerializeField, Range(0.1f, 0.95f)]
    private float surfaceNormalThreshold = 0.7f;

    private SensorPlayerController playerController;

    // Controllerがある場合は同じSOの角度を使用し、設定の食い違いを防ぐ。
    private float ResolvedSurfaceNormalThreshold
    {
        get
        {
            if (playerController == null)
                playerController = GetComponent<SensorPlayerController>();
            return playerController != null
                ? playerController.GroundNormalThreshold : surfaceNormalThreshold;
        }
    }

    // 地形ごとに記録し、複数の壁との接触に対応する。
    private readonly Dictionary<Collider, int> contacts =
        new Dictionary<Collider, int>();

    // 斜面が合流する先端を横壁として検出した接触だけ、水平法線を保持する。
    private readonly Dictionary<Collider, (float normalX, Collider body)> tipWallNormals =
        new Dictionary<Collider, (float normalX, Collider body)>();

    private readonly List<Collider> removalBuffer =
        new List<Collider>();

    private int blockedDirections;
    private int strictStageLayers;

    // 明示的な地形レイヤーは初期化時に取得し、物理更新ごとの文字列照会を避ける。
    private void Awake()
    {
        strictStageLayers = LayerMask.GetMask("StageObject", "StageCollider");
    }

    public void RefreshContacts(int fallbackLayers)
    {
        blockedDirections = 0;
        removalBuffer.Clear();

        foreach (KeyValuePair<Collider, int> pair in contacts)
        {
            if (!IsValidTerrain(pair.Key, fallbackLayers, tipWallNormals.ContainsKey(pair.Key)))
            {
                removalBuffer.Add(pair.Key);
            }
            else
            {
                blockedDirections |= pair.Value;
            }
        }

        // 無効化・削除された地形の記録を取り除く。
        foreach (Collider target in removalBuffer)
        {
            contacts.Remove(target);
            tipWallNormals.Remove(target);
        }
    }

    // 本当の横壁だけを記録し、接続した床の頂点はプレイヤー側で処理する。
    public void RecordContact(
        Collision collision,
        int fallbackLayers,
        SensorPlayerController controller = null,
        float tipWallNormalX = 0f, Collider tipWallBody = null)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        Collider target = collision.collider;

        if (!IsValidTerrain(target, fallbackLayers, tipWallNormalX != 0f))
        {
            RemoveContact(target, fallbackLayers);
            return;
        }

        // 尖った側面の法線はControllerで実形状から確認済み。斜面扱いで消さない。
        int directions = tipWallNormalX > 0f ? BLOCK_LEFT : tipWallNormalX < 0f ? BLOCK_RIGHT : 0;
        if (directions != 0) tipWallNormals[target] = (tipWallNormalX, tipWallBody);
        else tipWallNormals.Remove(target);

        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Vector3 normal = contact.normal;

            // 横スクロールに関係しない奥行き方向の面を除外する。
            if (Mathf.Abs(normal.z) > 0.5f)
            {
                continue;
            }

            normal = new Vector3(
                normal.x,
                normal.y,
                0f
            ).normalized;

            // 床・天井・歩ける斜面を壁として扱わない。
            if (Mathf.Abs(normal.y) >= ResolvedSurfaceNormalThreshold)
            {
                continue;
            }

            if (tipWallNormalX == 0f && controller != null &&
                controller.TryRecordWalkableCrestContact(target, contact, normal))
                continue;

            // 法線は壁からプレイヤー側へ向く。
            if (normal.x > 0f)
            {
                directions |= BLOCK_LEFT;
            }
            else if (normal.x < 0f)
            {
                directions |= BLOCK_RIGHT;
            }
        }

        // 同じ地形でも、壁面から床面へ接触が変わったら解除する。
        if (directions == 0)
        {
            contacts.Remove(target);
        }
        else
        {
            contacts[target] = directions;
        }

        RefreshContacts(fallbackLayers);
    }

    public void RemoveContact(
        Collider target,
        int fallbackLayers)
    {
        if (target != null)
        {
            contacts.Remove(target);
            tipWallNormals.Remove(target);
        }

        RefreshContacts(fallbackLayers);
    }

    // Controllerの先端照会にも通常の壁レイヤー・有効条件を使用する。
    internal bool CanRecordTerrain(Collider target, int fallbackLayers)
    {
        return isActiveAndEnabled && IsValidTerrain(target, fallbackLayers);
    }

    // 有効な先端壁の水平法線だけを、Stageの押し出し処理へ渡す。
    internal float GetTipWallNormal(Collider target, Collider body)
    {
        return isActiveAndEnabled && target != null && target.enabled &&
            target.gameObject.activeInHierarchy && tipWallNormals.TryGetValue(target, out var tip) &&
            tip.body == body ? tip.normalX : 0f;
    }

    public bool IsBlocked(float horizontalSpeed)
    {
        if (!isActiveAndEnabled)
        {
            return false;
        }

        if (horizontalSpeed > 0f)
        {
            return (blockedDirections & BLOCK_RIGHT) != 0;
        }

        if (horizontalSpeed < 0f)
        {
            return (blockedDirections & BLOCK_LEFT) != 0;
        }

        return false;
    }

    private bool IsValidTerrain(
        Collider target,
        int fallbackLayers, bool confirmedTip = false)
    {
        int layers = wallLayers.value != 0
            ? wallLayers.value
            : fallbackLayers;
        // Controllerで本体との衝突を確認したStageの先端だけは、壁設定との違いで捨てない。
        if (confirmedTip) layers |= strictStageLayers;

        return target != null &&
            target.enabled &&
            !target.isTrigger &&
            target.gameObject.activeInHierarchy &&
            target.transform != transform &&
            !target.transform.IsChildOf(transform) &&
            (layers & (1 << target.gameObject.layer)) != 0;
    }

    public void ClearContacts()
    {
        contacts.Clear();
        tipWallNormals.Clear();
        removalBuffer.Clear();
        blockedDirections = 0;
    }

    private void OnDisable()
    {
        ClearContacts();
    }
}
