using System;
using System.Threading.Tasks;
using Dalamud.Utility;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace PoseKit.Body.Sounds;

/// <summary>
/// PoseKit's own sound output: clips mixed with their loudness, side and room, over WASAPI shared mode (about 30 ms behind)
/// on the device the game's sound is on, or waveOut where that can't be opened. Opened in the background by the first
/// sound and again after the device changed or went away; sounds meanwhile are left out.
/// </summary>
/// <remarks>Adapted from Slappy &amp; Grabby (GPL-3.0, see THIRD-PARTY-NOTICES.md): Sounds.cs and SoundFx.cs, with its
/// reverb's settings fixed at their defaults.</remarks>
public sealed class SoundOut : IDisposable
{
    private const int Rate = SoundSynth.Rate;

    /// <summary>Which sounds are silent now, read by the ones already playing too.</summary>
    private sealed class Hush
    {
        public volatile bool Effects, Voices;
    }

    private sealed record Output(IWavePlayer Player, MixingSampleProvider Mixer, Reverb Room, string Device);

    private readonly Hush hush = new();
    private readonly object gate = new();
    private volatile Output? output;
    private bool opening, disposed;
    private volatile bool stopped;
    private volatile string wantedDevice = "";
    private bool watching;
    private bool watchOff = Util.IsWine();
    private long watchAt;

    /// Why nothing plays, for the Debug panel; empty while fine.
    public string Failure { get; private set; } = "";
    public string Status => output is { } o ? $"{o.Player.GetType().Name}, {o.Mixer.WaveFormat.SampleRate} Hz mixed" : opening ? "opening" : Failure.Length > 0 ? Failure : "not opened yet";
    /// After nothing could be opened (a headset unplugged with no other output): not tried again before this.
    private long retryAt;
    private long usedAt;

    public void Dispose()
    {
        Output? was;
        lock (gate)
        {
            disposed = true;
            was = output;
            output = null;
        }
        Close(was);
    }

    /// Which sounds go quiet: the game tabbed out with that sound of its own kept for the front.
    public void SetHush(bool effects, bool voices)
    {
        hush.Effects = effects;
        hush.Voices = voices;
    }

    /// Nothing going on: closed after a minute, rather than mixing silence for the rest of the session.
    public void RestWhenIdle()
    {
        Output? was;
        lock (gate)
        {
            if (output == null || opening || Environment.TickCount64 - usedAt < 60000) return;
            was = output;
            output = null;
        }
        Task.Run(() => Close(was));
    }

    /// Opens the output ahead of the first sound, so it isn't lost.
    public void Warm()
    {
        usedAt = Environment.TickCount64;
        lock (gate)
        {
            if (disposed || opening || Environment.TickCount64 < retryAt || (output != null && !stopped)) return;
            opening = true;
        }
        Task.Run(Open);
    }

    /// Plays a clip: <paramref name="pan"/> -1 left to 1 right, <paramref name="smooth"/> under 1 duller, and
    /// <paramref name="send"/> of it into the room.
    public void Play(float[] clip, float gain, float pan, bool voice, float smooth, float send)
    {
        usedAt = Environment.TickCount64;
        if (output is not { } o || stopped)
        {
            Warm();
            return;
        }
        if (voice ? hush.Voices : hush.Effects) return;
        // Equal power, as loud in the middle as it was.
        var angle = (pan + 1f) * MathF.PI / 4f;
        o.Mixer.AddMixerInput(new Voice(clip, gain * MathF.Cos(angle), gain * MathF.Sin(angle), smooth, hush, voice));
        if (send > 0f) o.Room.Input.AddMixerInput(new Voice(clip, gain * send, null, smooth, hush, voice));
    }

    /// Every few seconds: which device the game's sound is on; moved since: opened again there by the next sound.
    public void Watch()
    {
        var now = Environment.TickCount64;
        if (watchOff || watching || output == null || now < watchAt) return;
        watchAt = now + 3000;
        watching = true;
        Task.Run(() =>
        {
            try
            {
                LookForGame();
            }
            finally
            {
                watching = false;
            }
        });
    }

    private void LookForGame()
    {
        if (watchOff) return;
        var current = output?.Device ?? "";
        try
        {
            wantedDevice = GameOutput.Find(current);
            if (current.Length > 0 && wantedDevice.Length > 0 && wantedDevice != current) stopped = true;
        }
        catch (Exception ex)
        {
            // Once is enough: the default device from now on.
            watchOff = true;
            wantedDevice = "";
            Plugin.Log.Warning($"[sound] couldn't look for the game's output ({ex.Message}): using the default device");
        }
    }

    private void Open()
    {
        Output? was, made = null;
        lock (gate)
        {
            was = output;
            output = null;
        }
        Close(was);
        try
        {
            if (was == null) LookForGame();
            stopped = false;
            made = Make();
            Failure = "";
        }
        catch (Exception ex)
        {
            retryAt = Environment.TickCount64 + 10000;
            Failure = $"no output could be opened: {ex.Message}";
            Plugin.Log.Warning($"[sound] {Failure}");
        }
        lock (gate)
        {
            opening = false;
            if (!disposed)
            {
                output = made;
                return;
            }
        }
        Close(made);
    }

    private Output Make()
    {
        var mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)) { ReadFully = true };
        var room = new Reverb();
        mixer.AddMixerInput((ISampleProvider)room);
        ISampleProvider feed = new Limiter(mixer);
        WasapiOut? wasapi = null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            MMDevice? device = null;
            if (wantedDevice.Length > 0)
            {
                try
                {
                    device = devices.GetDevice(wantedDevice);
                    if (device.State != DeviceState.Active) device = null;
                }
                catch (Exception)
                {
                    device = null;
                }
            }
            device ??= devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            // Mixed at the device's own rate, so Windows needn't convert it.
            var rate = device.AudioClient.MixFormat.SampleRate;
            wasapi = new WasapiOut(device, AudioClientShareMode.Shared, true, 30);
            var mine = wasapi;
            wasapi.PlaybackStopped += (_, _) =>
            {
                if (ReferenceEquals(output?.Player, mine)) stopped = true;
            };
            wasapi.Init(rate > 0 && rate != Rate ? new WdlResamplingSampleProvider(feed, rate) : feed);
            wasapi.Play();
            return new Output(wasapi, mixer, room, device.ID);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning($"[sound] the low-delay output couldn't open ({ex.Message}): the plain one used");
            try
            {
                wasapi?.Dispose();
            }
            catch (Exception)
            {
                // Half opened: nothing more to let go of.
            }
        }
        var plain = new WaveOutEvent { DesiredLatency = 90, NumberOfBuffers = 3 };
        plain.Init(feed);
        plain.Play();
        return new Output(plain, mixer, room, "");
    }

    private static void Close(Output? was)
    {
        if (was == null) return;
        try
        {
            was.Player.Stop();
            was.Player.Dispose();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug($"[sound] closing: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- what's mixed

    /// <summary>One clip playing: mono into stereo with its loudness and side, or into the room as it is (no right).</summary>
    private sealed class Voice(float[] clip, float left, float? right, float smooth, Hush hush, bool voice) : ISampleProvider
    {
        private int at;
        private float low;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, right == null ? 1 : 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var step = right == null ? 1 : 2;
            var frames = Math.Min(count / step, clip.Length - at);
            // Hushed: still running on, silent, and back where it would be once it's heard again.
            var on = (voice ? hush.Voices : hush.Effects) ? 0f : 1f;
            for (var i = 0; i < frames; i++)
            {
                low = smooth >= 1f ? clip[at + i] : low + (clip[at + i] - low) * smooth;
                buffer[offset + i * step] = low * left * on;
                if (right is { } r) buffer[offset + i * step + 1] = low * r * on;
            }
            at += frames;
            return frames * step;
        }
    }

    /// <summary>Several loud ones at once bent gently under full scale instead of cut off.</summary>
    private sealed class Limiter(ISampleProvider source) : ISampleProvider
    {
        private const float Knee = 0.8f;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            var read = source.Read(buffer, offset, count);
            for (var i = offset; i < offset + read; i++)
            {
                var x = MathF.Abs(buffer[i]);
                if (x > Knee) buffer[i] = MathF.CopySign(Knee + (1f - Knee) * MathF.Tanh((x - Knee) / (1f - Knee)), buffer[i]);
            }
            return read;
        }
    }

    /// <summary>The room: a stereo Freeverb after a short pre-delay, always running, silent with nothing sent in.</summary>
    private sealed class Reverb : ISampleProvider
    {
        // S&G's defaults (its developer window's Sound FX).
        private const float Wet = 0.08f * 3f, Feedback = 0.2f * 0.28f + 0.7f, Damp = 0.6f * 0.4f, Width = 0.5f;
        private const float Near = Wet * (Width / 2f + 0.5f), Across = Wet * ((1f - Width) / 2f);
        private const int PreDelay = (int)(0.012f * Rate), Spread = 23;
        private static readonly int[] CombTuning = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
        private static readonly int[] PassTuning = [556, 441, 341, 225];

        private readonly Comb[] combLeft = Array.ConvertAll(CombTuning, n => new Comb(n)), combRight = Array.ConvertAll(CombTuning, n => new Comb(n + Spread));
        private readonly Pass[] passLeft = Array.ConvertAll(PassTuning, n => new Pass(n)), passRight = Array.ConvertAll(PassTuning, n => new Pass(n + Spread));
        private readonly float[] delay = new float[PreDelay];
        private int delayAt;
        private float[] mono = new float[4096];

        public MixingSampleProvider Input { get; } = new(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 1)) { ReadFully = true };
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var frames = count / 2;
            if (mono.Length < frames) mono = new float[frames];
            Input.Read(mono, 0, frames);
            for (var i = 0; i < frames; i++)
            {
                var input = delay[delayAt] * 0.015f;
                delay[delayAt] = mono[i];
                delayAt = (delayAt + 1) % PreDelay;
                float left = 0f, right = 0f;
                for (var c = 0; c < combLeft.Length; c++)
                {
                    left += combLeft[c].Step(input);
                    right += combRight[c].Step(input);
                }
                for (var p = 0; p < passLeft.Length; p++)
                {
                    left = passLeft[p].Step(left);
                    right = passRight[p].Step(right);
                }
                buffer[offset + i * 2] = left * Near + right * Across;
                buffer[offset + i * 2 + 1] = right * Near + left * Across;
            }
            return frames * 2;
        }

        private sealed class Comb(int size)
        {
            private readonly float[] buffer = new float[size];
            private int at;
            private float store;

            public float Step(float input)
            {
                var output = buffer[at];
                store = output * (1f - Damp) + store * Damp;
                buffer[at] = input + store * Feedback;
                if (++at >= buffer.Length) at = 0;
                return output;
            }
        }

        private sealed class Pass(int size)
        {
            private readonly float[] buffer = new float[size];
            private int at;

            public float Step(float input)
            {
                var held = buffer[at];
                buffer[at] = input + held * 0.5f;
                if (++at >= buffer.Length) at = 0;
                return held - input;
            }
        }
    }
}
