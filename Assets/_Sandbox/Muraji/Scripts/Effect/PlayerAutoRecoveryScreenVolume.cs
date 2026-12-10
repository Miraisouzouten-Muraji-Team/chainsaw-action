using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// 回復対象のPlayerHealthに合わせて、専用VolumeのWeightを調整する。
[DisallowMultipleComponent]
[RequireComponent(typeof(Volume))]
public sealed class PlayerAutoRecoveryScreenVolume : MonoBehaviour
{
    [Tooltip("回復演出の対象にするPlayerHealthです。空欄なら親から取得します。")]
    [SerializeField] private PlayerHealth playerHealth;

    private static readonly HashSet<PlayerAutoRecoveryScreenVolume> activeVolumes = new();
    private Volume recoveryVolume;

    // この回復Volumeが専用Profileを使用する状態で登録する。
    private void Awake()
    {
        recoveryVolume = GetComponent<Volume>();
        if (playerHealth == null)
            playerHealth = GetComponentInParent<PlayerHealth>();

        if (!HasUsableProfile())
        {
            Debug.LogError("回復画面演出には、自動回復用Overrideだけを設定した専用Volume Profileを指定してください。", this);
            enabled = false;
            return;
        }

        recoveryVolume.isGlobal = true;
        recoveryVolume.weight = 0f;
    }

    // 有効な専用Volumeを被ダメとの優先判定に登録する。
    private void OnEnable()
    {
        activeVolumes.Add(this);
        ApplyWeight();
    }

    // カメラがVolumeを評価する前に、フェード中の濃さを反映する。
    private void LateUpdate()
    {
        ApplyWeight();
    }

    // 無効化直後に回復演出を解除する。
    private void OnDisable()
    {
        activeVolumes.Remove(this);
        if (recoveryVolume != null && HasUsableProfile())
            recoveryVolume.weight = 0f;
    }

    // 自動回復用のOverrideだけを持つVolume Profileかを確認する。
    private bool HasUsableProfile()
    {
        VolumeProfile profile = recoveryVolume != null ? recoveryVolume.sharedProfile : null;
        return profile != null && profile.components.Count == 1 &&
            profile.TryGet<PlayerAutoRecoveryScreenOverride>(out _);
    }

    // 有効な専用Volumeにだけ、対象プレイヤーの濃さを設定する。
    private void ApplyWeight()
    {
        if (recoveryVolume == null || !recoveryVolume.isActiveAndEnabled)
            return;

        recoveryVolume.weight = playerHealth != null ? playerHealth.RecoveryScreenOpacity : 0f;
    }

    // 同じプレイヤーの専用Volumeが回復演出を表示する間、赤い縁を抑える。
    internal static bool HasPriority(PlayerHealth health)
    {
        if (health == null || !health.HasRecoveryScreenPriority)
            return false;

        foreach (PlayerAutoRecoveryScreenVolume source in activeVolumes)
        {
            if (source == null || source.playerHealth != health ||
                source.recoveryVolume == null || !source.recoveryVolume.isActiveAndEnabled)
                continue;

            VolumeProfile profile = source.recoveryVolume.sharedProfile;
            if (profile != null && profile.TryGet<PlayerAutoRecoveryScreenOverride>(out var recovery) &&
                recovery.active && recovery.intensity.overrideState && recovery.intensity.value > 0f)
                return true;
        }

        return false;
    }
}
