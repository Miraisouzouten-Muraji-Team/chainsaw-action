using System;
using UnityEngine;
using UnityEngine.Audio;

public class SettingsManager : MonoBehaviour
{
    public static SettingsManager Instance { get; private set; }

    [Header("Audio Mixer")]
    [SerializeField]
    private AudioMixer audioMixer;

    [Header("Exposed Parameter Names")]
    [SerializeField]
    private string masterVolumeParameter = "MasterVolume";

    [SerializeField]
    private string bgmVolumeParameter = "BGMVolume";

    [SerializeField]
    private string seVolumeParameter = "SEVolume";

    public GameSettingsData Current { get; private set; }

    public event Action<GameSettingsData> OnSettingsChanged;

    private const float DefaultVolume = 0.8f;
    private bool mixerReady;

    private const string MasterVolumeKey =
        "Settings_MasterVolume";

    private const string BgmVolumeKey =
        "Settings_BgmVolume";

    private const string SeVolumeKey =
        "Settings_SeVolume";

    private const string ChainsawModeKey =
        "Settings_ChainsawMode";

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;

        DontDestroyOnLoad(gameObject);

        // AwakeÇ≈ÇÕê›íËílÇæÇØì«Ç›çûÇﬁ
        Load();
    }

    private void Start()
    {
        // AudioMixerÇ÷ÇÃîΩâfÇÕStartÇ≈çsÇ§
        if (audioMixer == null)
        {
            Debug.LogError("Assign GameAudioMixer to SettingsManager.", this);
            return;
        }

        mixerReady = true;
        ApplyAll();
    }

    // =========================
    // Master Volume
    // =========================

    public void SetMasterVolume(float value)
    {
        Current.MasterVolume = NormalizeVolume(value);

        ApplyMasterVolume();

        OnSettingsChanged?.Invoke(Current);
    }

    // =========================
    // BGM Volume
    // =========================

    public void SetBgmVolume(float value)
    {
        Current.BgmVolume = NormalizeVolume(value);

        ApplyBgmVolume();

        OnSettingsChanged?.Invoke(Current);
    }

    // =========================
    // SE Volume
    // =========================

    public void SetSeVolume(float value)
    {
        Current.SeVolume = NormalizeVolume(value);

        ApplySeVolume();

        OnSettingsChanged?.Invoke(Current);
    }

    // =========================
    // Aim
    // =========================

    public void SetChainsawMode(ChainsawInputMode mode)
    {
        Current.ChainsawMode = mode;

        OnSettingsChanged?.Invoke(Current);
    }

    // =========================
    // Save
    // =========================

    public void Save()
    {
        PlayerPrefs.SetFloat(
            MasterVolumeKey,
            Current.MasterVolume
        );

        PlayerPrefs.SetFloat(
            BgmVolumeKey,
            Current.BgmVolume
        );

        PlayerPrefs.SetFloat(
            SeVolumeKey,
            Current.SeVolume
        );

        PlayerPrefs.SetInt(
            ChainsawModeKey,
            (int)Current.ChainsawMode
        );

        PlayerPrefs.Save();
    }

    // =========================
    // Load
    // =========================

    private void Load()
    {
        Current = new GameSettingsData
        {
            MasterVolume = NormalizeVolume(PlayerPrefs.GetFloat(MasterVolumeKey, DefaultVolume)),

            BgmVolume = NormalizeVolume(PlayerPrefs.GetFloat(BgmVolumeKey, DefaultVolume)),

            SeVolume = NormalizeVolume(PlayerPrefs.GetFloat(SeVolumeKey, DefaultVolume)),

            ChainsawMode =
                (ChainsawInputMode)
                PlayerPrefs.GetInt(
                    ChainsawModeKey,
                    (int)ChainsawInputMode.Hold
                )
        };
    }

    // =========================
    // Apply
    // =========================

    private void ApplyAll()
    {
        ApplyMasterVolume();
        ApplyBgmVolume();
        ApplySeVolume();
    }

    private void ApplyMasterVolume()
    {
        SetMixerVolume(
            masterVolumeParameter,
            Current.MasterVolume
        );
    }

    private void ApplyBgmVolume()
    {
        SetMixerVolume(
            bgmVolumeParameter,
            Current.BgmVolume
        );
    }

    private void ApplySeVolume()
    {
        SetMixerVolume(
            seVolumeParameter,
            Current.SeVolume
        );
    }

    private static float NormalizeVolume(float value)
    {
        return float.IsFinite(value) ? Mathf.Clamp01(value) : DefaultVolume;
    }

    private void SetMixerVolume(
        string parameter,
        float value)
    {
        if (!mixerReady)
            return;

        float db =
            value <= 0.0001f
                ? -80f
                : Mathf.Log10(value) * 20f;

        if (!audioMixer.SetFloat(parameter, db))
        {
            Debug.LogError($"Failed to set {parameter} on {audioMixer.name}.", this);
        }
    }
}