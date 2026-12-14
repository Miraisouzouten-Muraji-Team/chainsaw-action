using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(SensorChainsawDigging))]
public sealed class PlayerBonusDiggingDissolve : MonoBehaviour
{
    private const string DEFAULT_DISSOLVE_PROPERTY = "_Dissolve";
    // SG_Barrierは1で全表示し、0で全体が消える。
    private const float VISIBLE_DISSOLVE = 1f;
    private const float HIDDEN_DISSOLVE = 0f;
    private const float FADE_OUT_SECONDS = 0.1f;

    [Tooltip("ボーナス食い込みによる無敵中、プレイヤーに表示するバリアのプレハブです。")]
    [SerializeField] private GameObject effectPrefab;

    [Tooltip("Prefabの取り付け先です。空欄なら、このコンポーネントのGameObjectに取り付けます。")]
    [SerializeField] private Transform attachPoint;

    [Tooltip("バリアの表示を制御するFloatプロパティの参照名です。SG_Barrierの _Dissolve は1で表示、0で非表示になります。")]
    [SerializeField] private string dissolveProperty = DEFAULT_DISSOLVE_PROPERTY;

    private readonly List<(Renderer Renderer, int MaterialIndex)> materialSlots = new();
    private SensorChainsawDigging digging;
    private GameObject effectInstance;
    private MaterialPropertyBlock properties;
    private int dissolveId;
    private double fadeOutStartTime = double.NaN;
    private bool warnedMissingProperty;

    // 食い込みの状態を取得し、バリア用の描画設定を用意する。
    private void Awake()
    {
        digging = GetComponent<SensorChainsawDigging>();
        properties = new MaterialPropertyBlock();
    }

    // 食い込み由来の無敵中に即表示し、無敵が終わった時点でフェードアウトする。
    private void LateUpdate()
    {
        // 被ダメージ処理と同じ無敵期限を使う。
        bool isProtected = effectPrefab != null && digging != null &&
            digging.IsBonusDamageProtected;

        if (isProtected)
        {
            if (effectInstance == null)
                SpawnEffect();
            else if (!double.IsNaN(fadeOutStartTime))
                ApplyDissolve(VISIBLE_DISSOLVE); // フェードアウト中に再発動したら全表示に戻す。

            fadeOutStartTime = double.NaN;
            return;
        }

        if (effectInstance == null) return;

        double now = Time.timeAsDouble;
        if (double.IsNaN(fadeOutStartTime))
            fadeOutStartTime = now;

        float progress = Mathf.Clamp01((float)((now - fadeOutStartTime) / FADE_OUT_SECONDS));
        ApplyDissolve(Mathf.Lerp(VISIBLE_DISSOLVE, HIDDEN_DISSOLVE, progress));
        if (progress >= 1f)
            RemoveEffect();
    }

    // プレイヤーの子にバリアを生成し、初回の描画から全表示にする。
    private void SpawnEffect()
    {
        Transform parent = attachPoint != null ? attachPoint : transform;
        effectInstance = Instantiate(effectPrefab, parent, false);

        string propertyName = string.IsNullOrWhiteSpace(dissolveProperty)
            ? DEFAULT_DISSOLVE_PROPERTY : dissolveProperty.Trim();
        dissolveId = Shader.PropertyToID(propertyName);

        materialSlots.Clear();
        foreach (Renderer renderer in effectInstance.GetComponentsInChildren<Renderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] != null && materials[i].HasFloat(dissolveId))
                    materialSlots.Add((renderer, i));
            }
        }

        if (materialSlots.Count == 0 && !warnedMissingProperty)
        {
            warnedMissingProperty = true;
            Debug.LogWarning($"PrefabのRendererに Float / Range の {propertyName} がありません。Shader GraphのReference名を確認してください。", this);
        }

        ApplyDissolve(VISIBLE_DISSOLVE);
        effectInstance.SetActive(true);
    }

    // 生成したバリアの描画設定にDissolveを反映する。
    private void ApplyDissolve(float value)
    {
        foreach (var slot in materialSlots)
        {
            if (slot.Renderer == null) continue;

            // 対象スロットの既存設定を引き継ぎ、生成したPrefabだけに上書きする。
            slot.Renderer.GetPropertyBlock(properties, slot.MaterialIndex);
            if (properties.isEmpty)
                slot.Renderer.GetPropertyBlock(properties);
            properties.SetFloat(dissolveId, value);
            slot.Renderer.SetPropertyBlock(properties, slot.MaterialIndex);
        }
    }

    // フェード完了時または無効化時にバリアと描画参照を片付ける。
    private void RemoveEffect()
    {
        if (effectInstance != null)
        {
            effectInstance.SetActive(false);
            Destroy(effectInstance);
            effectInstance = null;
        }

        materialSlots.Clear();
        fadeOutStartTime = double.NaN;
    }

    // プレイヤーやこのコンポーネントが無効になったら即座にバリアを片付ける。
    private void OnDisable()
    {
        RemoveEffect();
    }
}
