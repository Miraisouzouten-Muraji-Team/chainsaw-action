using UnityEngine;

// 残りHPに応じた画面の赤の濃さを設定する。
[CreateAssetMenu(menuName = "Player/PlayerDamageScreenData")]
public sealed class PlayerDamageScreenData : ScriptableObject
{
    [Tooltip("Xは残りHPの割合です。0がHP 0%、0.2が20%、1が100%です。Yは赤の濃さで、0が演出なし、1がVolume Profileに設定した色の濃さです。")]
    [SerializeField]
    private AnimationCurve tintByRemainingHealth = new AnimationCurve(
        new Keyframe(0f, 1f, -1.75f, -1.75f),
        new Keyframe(0.2f, 0.65f, -1.75f, -0.5625f),
        new Keyframe(1f, 0.2f, -0.5625f, -0.5625f));

    // 残りHPの割合を、赤をかける強さへ変換する。
    public float EvaluateTint(float remainingHealth)
    {
        if (tintByRemainingHealth == null || tintByRemainingHealth.length == 0)
            return 1f;

        float strength = tintByRemainingHealth.Evaluate(Mathf.Clamp01(remainingHealth));
        return float.IsNaN(strength) ? 1f : Mathf.Clamp01(strength);
    }
}
