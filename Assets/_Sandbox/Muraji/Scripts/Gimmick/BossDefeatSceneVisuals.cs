using DG.Tweening;
using Project.InGame.Boss;
using UnityEngine;

// ボスの撃破通知で、シーン内のライト色と指定した背景を切り替える。
[DisallowMultipleComponent]
public sealed class BossDefeatSceneVisuals : MonoBehaviour
{
    [Tooltip("撃破を監視するボスのBossHealthです。空欄の場合、同じシーンに有効なボスが1体だけなら自動取得します。")]
    [SerializeField] private BossHealth bossHealth;

    [Header("撃破後の照明")]
    [Tooltip("色を変えるDirectional Lightです。空欄の場合、このオブジェクトのLightを使用します。")]
    [SerializeField] private Light directionalLight;

    [Tooltip("ボスを倒した後に、ライトをこの色へ変化させます。")]
    [SerializeField] private Color defeatedLightColor = Color.white;

    [Tooltip("撃破前のライト色から撃破後の色へ変わるまでの秒数です。0ならすぐに切り替わります。")]
    [SerializeField, Min(0f)] private float lightColorTransitionSeconds = 2f;

    [Header("撃破後の背景")]
    [Tooltip("画像を切り替える背景のSpriteRendererです。遠景を変更する場合はFarObjectを指定します。")]
    [SerializeField] private SpriteRenderer backgroundRenderer;

    [Tooltip("撃破後に表示する背景画像です。Spriteとしてインポートした画像を指定します。")]
    [SerializeField] private Sprite defeatedBackground;

    private BossHealth observedBoss;
    private bool started;
    private Color? previousLightColor;
    private Tween lightColorTween;
    private Sprite previousBackground;
    private bool backgroundChanged;

    // Inspectorで未指定なら、このオブジェクトのライトを使う。
    private void Awake()
    {
        if (directionalLight == null) directionalLight = GetComponent<Light>();
    }

    // ボスの撃破と、プレイヤー復活時の敵の再生成を監視する。
    private void OnEnable()
    {
        EnemyRespawnManager.LayerObjectsReset += OnLayerObjectsReset;
        BindBoss();
        if (started) SynchronizeVisuals();
    }

    // 全てのAwakeでHPが初期化された後に、初回の表示状態を確認する。
    private void Start()
    {
        started = true;
        SynchronizeVisuals();
    }

    // 無効化やシーン終了時に、購読と進行中の色変化を止める。
    private void OnDisable()
    {
        EnemyRespawnManager.LayerObjectsReset -= OnLayerObjectsReset;
        if (observedBoss != null) observedBoss.Died -= ApplyDefeatVisuals;
        lightColorTween?.Kill();
    }

    // 同じシーンの復活で旧個体が入れ替わったら、新しいBossHealthへつなぎ直す。
    private void OnLayerObjectsReset(EnemyRespawnManager manager)
    {
        if (manager.gameObject.scene != gameObject.scene) return;
        BindBoss(manager);
        SynchronizeVisuals();
    }

    // 指定したボスを優先し、未指定時や再生成後は同じシーンで有効な1体を監視する。
    private void BindBoss(EnemyRespawnManager manager = null)
    {
        if (observedBoss != null) observedBoss.Died -= ApplyDefeatVisuals;

        if (bossHealth != null) observedBoss = bossHealth;
        if (observedBoss == null || observedBoss.gameObject.scene != gameObject.scene ||
            (manager != null && manager.IsRetiredByReset(observedBoss)))
            observedBoss = FindSceneBoss();

        if (observedBoss != null) observedBoss.Died += ApplyDefeatVisuals;
    }

    // 他のシーンや複数ボスとの誤接続を防ぎ、候補が1体のときだけ自動選択する。
    private BossHealth FindSceneBoss()
    {
        BossHealth found = null;
        foreach (BossHealth candidate in FindObjectsByType<BossHealth>(FindObjectsSortMode.None))
        {
            if (!candidate.isActiveAndEnabled || candidate.gameObject.scene != gameObject.scene) continue;
            if (found != null)
            {
                Debug.LogWarning("撃破時の背景切り替えには、監視対象のBossHealthを指定してください。", this);
                return null;
            }
            found = candidate;
        }
        return found;
    }

    // 撃破済みなら演出を適用し、生きたボスへ戻った場合は元の表示に戻す。
    private void SynchronizeVisuals()
    {
        if (observedBoss == null) return;
        if (observedBoss.gameObject.activeInHierarchy)
        {
            if (observedBoss.IsDead) ApplyDefeatVisuals();
            else RestoreBattleVisuals();
        }
        else if (observedBoss.TryGetComponent(out BossController controller) && controller.IsDefeatComplete)
        {
            ApplyDefeatVisuals();
        }
    }

    // HPが0になったとき、ライトの色変化を始めて背景のSpriteを切り替える。
    private void ApplyDefeatVisuals()
    {
        StartLightColorTransition();

        if (!backgroundChanged && backgroundRenderer != null && defeatedBackground != null)
        {
            previousBackground = backgroundRenderer.sprite;
            backgroundChanged = true;
            backgroundRenderer.sprite = defeatedBackground;
        }
    }

    // 現在のライト色を基準に、ゲームの時間に合わせてゆっくり撃破後の色へ近づける。
    private void StartLightColorTransition()
    {
        Light light = directionalLight;
        if (light == null || light.type != LightType.Directional || lightColorTween != null) return;

        Color startColor = light.color;
        Color targetColor = defeatedLightColor;
        if (startColor.Equals(targetColor)) return;

        previousLightColor ??= startColor;
        if (lightColorTransitionSeconds <= 0f)
        {
            light.color = targetColor;
            return;
        }

        lightColorTween = DOVirtual.Float(0f, 1f, lightColorTransitionSeconds, progress =>
        {
            if (light != null) light.color = Color.Lerp(startColor, targetColor, progress);
        }).SetEase(Ease.InOutSine)
            .SetUpdate(UpdateType.Normal, false)
            .SetAutoKill(true)
            .OnKill(() => lightColorTween = null);
    }

    // ボスが再生成されたときに、切り替え前のライト色と背景を復元する。
    private void RestoreBattleVisuals()
    {
        lightColorTween?.Kill();
        if (previousLightColor.HasValue && directionalLight != null)
            directionalLight.color = previousLightColor.Value;
        if (backgroundChanged && backgroundRenderer != null)
            backgroundRenderer.sprite = previousBackground;

        previousLightColor = null;
        previousBackground = null;
        backgroundChanged = false;
    }
}
