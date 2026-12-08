using System.Collections;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

/// <summary>死亡SEの再生中だけ、敵本体から独立して存在する。</summary>
[AddComponentMenu("")]
internal sealed class EnemyDeathSoundPlayback : MonoBehaviour
{
    internal static void Play(
        Scene scene, AudioClip clip, AudioMixerGroup outputMixerGroup, float speed, float volume)
    {
        if (volume <= 0f || !scene.isLoaded || !clip.LoadAudioData())
            return;

        // 親を持たないシーン内オブジェクトにして、敵の破棄とシーンのアンロードを区別する。
        GameObject playback = new GameObject("Enemy Death Sound");
        SceneManager.MoveGameObjectToScene(playback, scene);

        AudioSource source = playback.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.clip = clip;
        source.outputAudioMixerGroup = outputMixerGroup;
        source.spatialBlend = 0f;
        source.pitch = speed;
        source.volume = volume;

        playback.AddComponent<EnemyDeathSoundPlayback>().StartCoroutine(PlayUntilComplete(source));
    }

    private static IEnumerator PlayUntilComplete(AudioSource source)
    {
        source.Play();

        // 時間の計算に頼らず、速度やポーズを反映した実際の再生終了を待つ。
        do
        {
            yield return null;
        }
        while (AudioListener.pause || source.isPlaying);

        Destroy(source.gameObject);
    }
}
