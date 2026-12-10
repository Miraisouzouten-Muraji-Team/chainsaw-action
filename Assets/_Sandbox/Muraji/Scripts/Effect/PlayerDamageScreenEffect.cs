using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// 自動回復中を除き、残りHPに応じた濃さで赤い縁を表示する。
[DisallowMultipleComponent]
[RequireComponent(typeof(Volume))]
public sealed class PlayerDamageScreenEffect : MonoBehaviour
{
    [Tooltip("残りHPがこの割合未満の間、赤い縁を表示します。50ならHPが50%未満で表示し、50%以上に回復すると消えます。0なら表示しません。")]
    [SerializeField, Range(0f, 100f)] private float persistentHealthPercent = 50f;

    [Tooltip("赤い縁の表示条件を判定するプレイヤーのPlayerHealthを指定します。未指定の場合は自分または親から取得します。独立したVolumeの場合は必ず指定してください。")]
    [SerializeField] private PlayerHealth playerHealth;

    [Tooltip("残りHPに応じた赤の濃さをカーブで設定するアセットです。")]
    [SerializeField] private PlayerDamageScreenData screenData;

    [Tooltip("被弾用Volumeの優先度です。通常のVolumeより大きくしてください。")]
    [SerializeField] private float volumePriority = 100f;

    private Volume damageVolume;
    private Vignette runtimeVignette;
    private Color vignetteBaseColor;
    private bool initialized;

    // 作成済みのProfileとVignetteを確認し、専用Volumeを非表示で初期化する。
    private void Awake()
    {
        damageVolume = GetComponent<Volume>();
        if (playerHealth == null)
            playerHealth = GetComponentInParent<PlayerHealth>();
        if (playerHealth == null)
            Debug.LogWarning("被弾画面演出：Player Healthに対象プレイヤーのPlayerHealthを指定してください。未設定の間は演出を表示しません。", this);
        if (screenData == null || damageVolume.sharedProfile == null)
        {
            Debug.LogError("被弾画面演出：Screen Dataと、被弾専用VolumeのProfileを設定してください。Profileは再生前にNewで作成します。", this);
            enabled = false;
            return;
        }

        // 欠損したOverrideは実行時に削除・作成せず、設定不備として知らせる。
        VolumeProfile profile = damageVolume.sharedProfile;
        foreach (VolumeComponent component in profile.components)
        {
            if (component != null) continue;
            Debug.LogError("被弾画面演出：Profile内に欠損したOverrideがあります。再生停止中に新しい被弾専用Profileを作成し、Vignetteを追加してください。", this);
            enabled = false;
            return;
        }

        if (!profile.TryGet<Vignette>(out Vignette vignette) || !vignette.active ||
            !vignette.intensity.overrideState || vignette.intensity.value <= 0f)
        {
            Debug.LogError("被弾画面演出：専用Profileに有効なVignetteを追加し、IntensityのチェックをONにして0より大きく設定してください。", this);
            enabled = false;
            return;
        }

        // このVolumeの実行時Profileだけに色を反映し、共有アセットの色を保持する。
        if (vignette.color.overrideState &&
            damageVolume.profile.TryGet<Vignette>(out Vignette instance))
        {
            runtimeVignette = instance;
            vignetteBaseColor = instance.color.value;
        }

        damageVolume.isGlobal = true;
        damageVolume.priority = volumePriority;
        damageVolume.weight = 0f;
        initialized = true;
    }

    // 敵の攻撃でHPが変わった直後にも表示を同期する。
    public void PlayDamageEffect()
    {
        RefreshAppearance();
    }

    // 有効化された時点とHP変更直後の状態を画面に反映する。
    private void OnEnable()
    {
        if (initialized && playerHealth != null)
            playerHealth.HealthChanged += HandleHealthChanged;
        RefreshAppearance();
    }

    // 回復開始と再被弾で、物理更新の順番を待たずに演出を切り替える。
    private void HandleHealthChanged(float currentHealth, float maxHealth)
    {
        RefreshAppearance();
    }

    // 描画前にフェードの終了を確認し、回復の余韻と赤い縁が同じフレームに重ならないようにする。
    private void LateUpdate()
    {
        RefreshAppearance();
    }

    // 自動回復が優先される間は赤い縁を消し、それ以外は既存の残りHP条件で更新する。
    private void RefreshAppearance()
    {
        if (!initialized || !isActiveAndEnabled || screenData == null ||
            damageVolume == null || !damageVolume.isActiveAndEnabled ||
            playerHealth == null || !playerHealth.isActiveAndEnabled ||
            playerHealth.MaxHealth <= 0f || playerHealth.IsDead)
        {
            ResetEffect();
            return;
        }

        if (PlayerAutoRecoveryScreenVolume.HasPriority(playerHealth))
        {
            ResetEffect();
            return;
        }

        float threshold = Mathf.Clamp01(persistentHealthPercent / 100f);
        if (playerHealth.CurrentHealth >= playerHealth.MaxHealth * threshold)
        {
            ResetEffect();
            return;
        }

        float healthRatio = playerHealth.CurrentHealth / playerHealth.MaxHealth;
        float strength = screenData.EvaluateTint(healthRatio);
        if (runtimeVignette != null)
        {
            // 赤の濃さだけを補間し、縁の広がりはVolume Profileの設定を使う。
            runtimeVignette.color.value = Color.Lerp(Color.white, vignetteBaseColor, strength);
            damageVolume.weight = strength > 0f ? 1f : 0f;
            return;
        }

        // ColorのOverrideがないProfileでは、Weightに濃さを反映する。
        damageVolume.weight = strength;
    }

    // 死亡・リスポーン・無効化の通知で表示を消し、実行時の色を初期値へ戻す。
    public void ResetEffect()
    {
        if (initialized && damageVolume != null)
            damageVolume.weight = 0f;
        if (runtimeVignette != null)
            runtimeVignette.color.value = vignetteBaseColor;
    }

    // 無効化後に赤い縁取りを残さない。Profileの参照は維持する。
    private void OnDisable()
    {
        if (playerHealth != null)
            playerHealth.HealthChanged -= HandleHealthChanged;
        ResetEffect();
    }
}
