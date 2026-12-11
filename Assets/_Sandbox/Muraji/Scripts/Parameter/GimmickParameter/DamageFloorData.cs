using UnityEngine;

[CreateAssetMenu(fileName = "DamageFloorData", menuName = "Gimmick/ダメージ床設定")]
public sealed class DamageFloorData : ScriptableObject
{
    [Tooltip("最大HPから0になるまでの合計接触秒数です。直線カーブなら、HPが半分のときはこの半分の時間で0になります。")]
    [SerializeField, Min(0.01f)] private float secondsToZero = 3f;

    [Tooltip("Xは合計接触時間の割合、Yは最大HPから失う累計割合です。(0,0)から(1,1)への直線で等速になります。下向きの変化で回復はしません。")]
    [SerializeField]
    private AnimationCurve damageCurve =
        AnimationCurve.Linear(0f, 0f, 1f, 1f);
    [Tooltip("食い込み中のダメ床被ダメの合計接触秒数")]
    [SerializeField] public float secondsToZeroDigging = 1f;

    [Tooltip("ボーナス食い込み中の床によるアクセル減速です。横軸は連続接触秒数、縦軸は累計で減らすアクセル値です。最初の点は(0,0)にしてください。")]
    [SerializeField]
    private AnimationCurve bonusAcceleratorLossBySeconds =
        AnimationCurve.Linear(0f, 0f, 1f, 12f);

    public float SecondsToZero => Mathf.Max(0.01f, secondsToZero);
    public float SecondsToZeroDigging => Mathf.Max(0.01f, secondsToZeroDigging);

    internal bool HasBonusAcceleratorLossCurve =>
        bonusAcceleratorLossBySeconds != null && bonusAcceleratorLossBySeconds.length > 1 &&
        bonusAcceleratorLossBySeconds[bonusAcceleratorLossBySeconds.length - 1].time > 0f;

    // 連続接触時間を累計のアクセル減少量へ換算し、最後のキー以降は値を保つ。
    internal float EvaluateBonusAcceleratorLoss(float elapsedSeconds)
    {
        if (!HasBonusAcceleratorLossCurve || elapsedSeconds <= 0f) return 0f;

        AnimationCurve curve = bonusAcceleratorLossBySeconds;
        float endTime = curve[curve.length - 1].time;
        float value = curve.Evaluate(Mathf.Min(elapsedSeconds, endTime)) - curve.Evaluate(0f);
        return float.IsNaN(value) || float.IsInfinity(value) ? 0f : Mathf.Max(0f, value);
    }

    // 接触時間の割合から累計減少割合を返し、開始点と終了点を保証する。
    public float EvaluateLoss(float normalizedTime)
    {
        if (normalizedTime <= 0f) return 0f;
        if (normalizedTime >= 1f) return 1f;

        float value = damageCurve != null && damageCurve.length > 0
            ? damageCurve.Evaluate(normalizedTime)
            : normalizedTime;

        // 不正なカーブ値でHPがNaNにならないよう、直線へ戻す。
        if (float.IsNaN(value) || float.IsInfinity(value))
            value = normalizedTime;

        return Mathf.Clamp01(value);
    }
}
