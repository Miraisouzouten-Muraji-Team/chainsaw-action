using System;
using System.Threading;
using UnityEngine;

// AudioSourceごとの波形に、扉演出とゴールで使う音量変化を掛ける。
[DisallowMultipleComponent]
[RequireComponent(typeof(AudioSource))]
public sealed class PlayerSoundTransitionFilter : MonoBehaviour
{
    private Ramp ramp;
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

    // 音声バッファ内の各サンプルをDSP時刻に応じて減衰させる。
    private void OnAudioFilterRead(float[] data, int channels)
    {
        Ramp current = Volatile.Read(ref ramp);
        if (current == null || channels <= 0) return;

        double start = AudioSettings.dspTime;
        if (start >= current.EndsAt || current.Duration <= 0d || current.From == current.To)
        {
            if (current.To == 0f) Array.Clear(data, 0, data.Length);
            else if (current.To != 1f)
                for (int i = 0; i < data.Length; i++)
                    data[i] *= current.To;
            return;
        }

        int rate = Volatile.Read(ref sampleRate);
        if (rate <= 0) return;
        for (int i = 0, sample = 0; i < data.Length; i += channels, sample++)
        {
            float gain = current.Evaluate(start + sample / (double)rate);
            for (int channel = 0; channel < channels; channel++)
                data[i + channel] *= gain;
        }
    }
}
