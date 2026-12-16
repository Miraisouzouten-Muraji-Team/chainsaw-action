using UnityEngine;

public class TutorialSE : MonoBehaviour
{
    [SerializeField] AudioClip openSe;
    [SerializeField] AudioClip closeSe;
    AudioSource audioSource;
    private void Awake()
    {
        audioSource = GetComponent<AudioSource>();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other.gameObject.CompareTag("Player"))
        {
            if (!audioSource) { Debug.LogError(gameObject.name + "：にAudioSourceをつけてください。"); }
            if (!openSe) { Debug.LogError(gameObject.name + "：のopenSeにサウンドをアタッチしてください。"); }
            audioSource.PlayOneShot(openSe);
        }
    }

    private void OnTriggerExit(Collider other)
    {
        if (other.gameObject.CompareTag("Player"))
        {
            if (!audioSource) { Debug.LogError(gameObject.name + "：にAudioSourceをつけてください。"); }
            if (!closeSe) { Debug.LogError(gameObject.name + "：のcloseSeにサウンドをアタッチしてください。"); }
            audioSource.PlayOneShot(closeSe);
        }
    }
}
