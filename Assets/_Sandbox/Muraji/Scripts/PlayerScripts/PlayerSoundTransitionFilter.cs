using System;
using System.Threading;
using UnityEngine;

// AudioSourceの波形に、場面全体と個別のSEに対する音量変化を掛ける。
[DisallowMultipleComponent]
[RequireComponent(typeof(AudioSource))]
public sealed class PlayerSoundTransitionFilter : MonoBehaviour
{
    private Ramp ramp;
    private Ramp cueRamp;
    private int sampleRate;

    // フェード開始時の値を固定し、メインスレッドとオーディオスレッドで共有する。
    internal sealed class Ramp
    {
        internal readonly double StartedAt;
        internal readonly double EndsAt;
        internal readonly float From;
        internal readonly float To;
        internal readonly double Duration;

        internal Ramp(double startedAt, double duration, float from, float to)
        {
            StartedAt = startedAt;
            EndsAt = startedAt + duration;
            Duration = duration;
            From = from;
            To = to;
        }

        // 範囲外では開始音量または終了音量を保つ。
        internal float Evaluate(double now)
        {
            if (Duration <= 0d || now >= EndsAt) return To;
            if (now <= StartedAt) return From;
            return From + (To - From) * (float)((now - StartedAt) / Duration);
        }
    }

    // フィルターを追加した時と音声デバイスの設定変更時にサンプルレートを取得する。
    private void OnEnable()
    {
        AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
        OnAudioConfigurationChanged(false);
    }

    // フィルターを破棄または無効化する時に音声設定の監視を解除する。
    private void OnDisable()
    {
        AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged;
    }

    // 音声設定の変更をオーディオスレッドが読める形で反映する。
    private void OnAudioConfigurationChanged(bool deviceWasChanged)
    {
        Volatile.Write(ref sampleRate, AudioSettings.outputSampleRate);
    }

    // 進入、解除、ゴールで新しく決まったフェードを波形処理へ渡す。
    internal void SetRamp(Ramp value)
    {
        Volatile.Write(ref ramp, value);
    }

    // この音源専用のフェードをオーディオスレッドに渡す。
    internal void SetCueRamp(Ramp value)
    {
        Volatile.Write(ref cueRamp, value);
    }

    // バッファの開始時点で音量が固定されていれば、各サンプルの時刻計算を省ける。
    private static bool IsSettled(Ramp value, double now) =>
        value == null || now >= value.EndsAt || value.Duration <= 0d || value.From == value.To;

    // 音声バッファに、場面共通と個別のフェードを乗算して反映する。
    private void OnAudioFilterRead(float[] data, int channels)
    {
        Ramp transition = Volatile.Read(ref ramp);
        Ramp cue = Volatile.Read(ref cueRamp);
        if ((transition == null && cue == null) || channels <= 0) return;

        double start = AudioSettings.dspTime;
        if (IsSettled(transition, start) && IsSettled(cue, start))
        {
            float gain = (transition?.To ?? 1f) * (cue?.To ?? 1f);
            if (gain == 0f) Array.Clear(data, 0, data.Length);
            else if (gain != 1f)
                for (int i = 0; i < data.Length; i++)
                    data[i] *= gain;
            return;
        }

        int rate = Volatile.Read(ref sampleRate);
        if (rate <= 0) return;
        for (int i = 0, sample = 0; i < data.Length; i += channels, sample++)
        {
            double now = start + sample / (double)rate;
            float gain = (transition?.Evaluate(now) ?? 1f) * (cue?.Evaluate(now) ?? 1f);
            for (int channel = 0; channel < channels; channel++)
                data[i + channel] *= gain;
        }
    }
}
