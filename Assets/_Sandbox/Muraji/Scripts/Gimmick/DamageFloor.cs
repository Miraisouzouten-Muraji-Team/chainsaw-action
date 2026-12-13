using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class DamageFloor : MonoBehaviour
{
    [Tooltip("HPが0になるまでの秒数と、減り方のカーブを設定するアセットです。")]
    [SerializeField] private DamageFloorData floorData;

    [Tooltip("手動で配置したダメージ領域を登録します。Is Triggerを有効にしたBox・Sphere・Capsule・Convex MeshColliderを使用してください。複数登録しても同じ対象へ重複加算しません。")]
    [SerializeField] private Collider[] damageColliders = new Collider[0];

    [Tooltip("床で実際にHPが減ったときの点滅時間です。接触中は減少するたびに延長し、床から離れるとこの秒数後に止まります。0なら床による点滅を行いません。無敵や硬直は付与しません。")]
    [SerializeField, Min(0f)] private float damageFlashDuration = 0.2f;

    private readonly List<PlayerHealth> players = new List<PlayerHealth>();
    private bool warnedMissingFlash;
    private AudioSource ambientSource;
    private HashSet<PlayerHealth> contacts = new();
    private HashSet<PlayerHealth> nextContacts = new();


    // 設定不足を通知する。既存Colliderの形状やTrigger設定は書き換えない。
    private void Awake()
    {
        if (floorData == null)
        {
            Debug.LogError("DamageFloor：ダメージ床設定を割り当ててください。", this);
            enabled = false;
            return;
        }

        if (damageColliders == null || damageColliders.Length == 0)
        {
            Debug.LogWarning("DamageFloor：ダメージ領域が未登録です。", this);
            return;
        }

        foreach (Collider zone in damageColliders)
        {
            if (!IsSupportedZone(zone))
                Debug.LogWarning("DamageFloor：未設定、非Trigger、または非対応形状の判定は無視します。", this);
        }
    }

    // 各物理更新で実際の重なりを調べ、接触中のプレイヤーだけへダメージを進める。
    private void FixedUpdate()
    {
        if (floorData == null || damageColliders == null) return;

        nextContacts.Clear();
        PlayerHealth.CopyActivePlayers(players);

        GimmickSoundPlayer.TryGetData(gameObject.scene, out var sounds);
        var ambient = sounds ? sounds.DamageFloorLoop : default;
        float far = ambient.Clip && ambient.Volume > 0f ? sounds.DamageFloorLoopFarDistance : 0f;
        float nearestSquared = far * far;

        foreach (PlayerHealth player in players)
        {
            if (player == null || !player.isActiveAndEnabled || player.IsDead)
                continue;

            Vector3 playerPosition = player.transform.position;
            foreach (Collider zone in damageColliders)
            {
                if (!IsSupportedZone(zone) || !zone.enabled || !zone.gameObject.activeInHierarchy)
                    continue;

                // 範囲外のColliderは簡易判定で飛ばし、近い床だけ実際の形状までの距離を調べる。
                if (far > 0f && zone.bounds.SqrDistance(playerPosition) < nearestSquared)
                    nearestSquared = Mathf.Min(nearestSquared, (zone.ClosestPoint(playerPosition) - playerPosition).sqrMagnitude);
                if (!player.OverlapsDamageZone(zone)) continue;

                nearestSquared = 0f;
                // 同じ床の複数Colliderへ触れても、接触中の再生は一度にする。
                nextContacts.Add(player);
                if (!contacts.Contains(player))
                    GimmickSoundPlayer.Play(GimmickSoundData.Event.DamageFloorContact, gameObject.scene);

                float healthBefore = player.CurrentHealth;
                player.ApplyFloorContact(floorData);

                // 重複判定などでHPが減らなかった場合や、死亡・無効化された場合は点滅させない。
                if (player != null && player.isActiveAndEnabled && !player.IsDead &&
                    player.CurrentHealth < healthBefore)
                {
                    PlayDamageFlash(player);
                }
                break;
            }
        }
        (contacts, nextContacts) = (nextContacts, contacts);
        UpdateAmbientLoop(sounds, ambient, far, nearestSquared);
    }

    // 床からの距離に応じて音量を決め、可聴範囲内だけ環境音をループする。
    private void UpdateAmbientLoop(GimmickSoundData sounds, GimmickSoundData.Cue ambient, float far, float nearestSquared)
    {
        if (far <= 0f || nearestSquared >= far * far)
        {
            StopAmbientLoop();
            return;
        }

        if (!ambientSource)
        {
            var emitter = new GameObject("Damage Floor Ambient SE");
            emitter.transform.SetParent(transform, false);
            ambientSource = emitter.AddComponent<AudioSource>();
            ambientSource.playOnAwake = false;
            ambientSource.loop = true;
            // カメラの奥行きによる減衰を避け、プレイヤーから床までの距離を使う。
            ambientSource.spatialBlend = 0f;
        }

        if (ambientSource.clip != ambient.Clip)
        {
            ambientSource.Stop();
            ambientSource.clip = ambient.Clip;
        }

        if (ambientSource.outputAudioMixerGroup != sounds.OutputMixerGroup)
            ambientSource.outputAudioMixerGroup = sounds.OutputMixerGroup;

        float fade = Mathf.InverseLerp(sounds.DamageFloorLoopNearDistance, far, Mathf.Sqrt(nearestSquared));
        ambientSource.volume = ambient.Volume * Mathf.SmoothStep(1f, 0f, fade);
        if (!ambientSource.isPlaying) ambientSource.Play();
    }

    // 音源を停止して、次に近づいたとき再利用できるようにする。
    private void StopAmbientLoop()
    {
        if (!ambientSource || !ambientSource.clip) return;
        ambientSource.Stop();
        ambientSource.clip = null;
    }

    // 床を無効化したら環境音を止め、次の接触に備えて履歴を消す。
    private void OnDisable()
    {
        contacts.Clear();
        nextContacts.Clear();
        StopAmbientLoop();
    }

    // 床スクリプトを破棄するとき、後から作った音源も破棄する。
    private void OnDestroy()
    {
        if (ambientSource) Destroy(ambientSource.gameObject);
    }

    // ダメージを受けたプレイヤーの共用点滅を呼ぶ。敵攻撃の無敵・硬直は変更しない。
    private void PlayDamageFlash(PlayerHealth player)
    {
        if (damageFlashDuration <= 0f) return;

        PlayerDamageMaterialFlash materialFlash =
            player.GetComponentInParent<PlayerDamageMaterialFlash>();
        if (materialFlash == null)
        {
            if (!warnedMissingFlash)
            {
                warnedMissingFlash = true;
                Debug.LogWarning(
                    "DamageFloor：被弾したPlayerHealthと同じオブジェクト、またはその親にPlayerDamageMaterialFlashを追加し、描画対象とマテリアルを設定してください。", this);
            }
            return;
        }

        materialFlash.PlayDamageFlash(damageFlashDuration);
    }

    // 重なり判定に使用できる、専用Triggerの形状かを確認する。
    private static bool IsSupportedZone(Collider zone)
    {
        return zone != null && zone.isTrigger &&
            (zone is BoxCollider || zone is SphereCollider || zone is CapsuleCollider ||
             (zone is MeshCollider mesh && mesh.convex));
    }
}
