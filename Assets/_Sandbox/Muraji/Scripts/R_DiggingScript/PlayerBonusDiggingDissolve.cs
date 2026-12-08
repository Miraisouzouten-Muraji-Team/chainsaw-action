using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(SensorChainsawDigging))]
public sealed class PlayerBonusDiggingDissolve : MonoBehaviour
{
    private const string DefaultDissolveProperty = "_DissolveAmount";

    [Tooltip("床・壁・天井のボーナス食い込み移動中にプレイヤーの子へ生成するPrefabです。")]
    [SerializeField] private GameObject effectPrefab;

    [Tooltip("Prefabの取り付け先です。空欄なら、このコンポーネントのGameObjectに取り付けます。")]
    [SerializeField] private Transform attachPoint;

    [Tooltip("Dissolveを1から0へ変える時間です。0ならすぐに表示します。")]
    [SerializeField, Min(0f)] private float dissolveSeconds = 0.25f;

    [Tooltip("Shader Graphの黒板に表示されるReference名です。")]
    [SerializeField] private string dissolveProperty = DefaultDissolveProperty;

    private readonly List<(Renderer Renderer, int MaterialIndex)> materialSlots = new();
    private SensorChainsawDigging digging;
    private GameObject effectInstance;
    private MaterialPropertyBlock properties;
    private int dissolveId;
    private float progress;
    private bool warnedMissingProperty;

    private void Awake()
    {
        digging = GetComponent<SensorChainsawDigging>();
        properties = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        if (digging == null || !digging.HasBonus || !digging.IsMovementDigging || effectPrefab == null)
        {
            RemoveEffect();
            return;
        }

        if (effectInstance == null)
        {
            SpawnEffect();
            return;
        }

        if (progress >= 1f) return;

        progress = dissolveSeconds <= 0f
            ? 1f
            : Mathf.Clamp01(progress + Time.deltaTime / dissolveSeconds);
        ApplyDissolve(1f - progress);
    }

    private void SpawnEffect()
    {
        Transform parent = attachPoint != null ? attachPoint : transform;
        effectInstance = Instantiate(effectPrefab, parent, false);
        effectInstance.SetActive(true);

        string propertyName = string.IsNullOrWhiteSpace(dissolveProperty)
            ? DefaultDissolveProperty : dissolveProperty.Trim();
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

        progress = dissolveSeconds <= 0f ? 1f : 0f;
        ApplyDissolve(1f - progress);
    }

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

    private void RemoveEffect()
    {
        if (effectInstance != null)
        {
            effectInstance.SetActive(false);
            Destroy(effectInstance);
            effectInstance = null;
        }

        materialSlots.Clear();
    }

    private void OnDisable()
    {
        RemoveEffect();
    }
}
