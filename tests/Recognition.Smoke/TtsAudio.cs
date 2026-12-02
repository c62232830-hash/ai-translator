using System.Globalization;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace Recognition.Smoke;

/// <summary>Generates 16 kHz mono float PCM with the installed Windows (SAPI) voices.</summary>
internal static class TtsAudio
{
    public static IReadOnlyList<(string Name, CultureInfo Culture)> InstalledVoices()
    {
        using var synth = new SpeechSynthesizer();
        return synth.GetInstalledVoices().Where(v => v.Enabled)
            .Select(v => (v.VoiceInfo.Name, v.VoiceInfo.Culture)).ToList();
    }

    public static float[] Synthesize(string text, string voiceName)
    {
        using var synth = new SpeechSynthesizer();
        synth.SelectVoice(voiceName);
        using var wav = new MemoryStream();
        synth.SetOutputToAudioStream(wav, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(text);
        synth.SetOutputToNull();

        var bytes = wav.ToArray();
        var samples = new float[bytes.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(bytes, i * 2) / 32768f;
        return samples;
    }

    /// <summary>Cuts leading/trailing samples quieter than <paramref name="threshold"/>.</summary>
    public static float[] TrimSilence(float[] samples, float threshold = 0.01f)
    {
        var start = Array.FindIndex(samples, s => Math.Abs(s) > threshold);
        var end = Array.FindLastIndex(samples, s => Math.Abs(s) > threshold);
        return start < 0 ? [] : samples[start..(end + 1)];
    }

    public static float[] Noise(double seconds, float amplitude, int seed = 42)
    {
        var rnd = new Random(seed);
        var samples = new float[(int)(seconds * 16000)];
        for (var i = 0; i < samples.Length; i++) samples[i] = (float)((rnd.NextDouble() * 2 - 1) * amplitude);
        return samples;
    }
}
