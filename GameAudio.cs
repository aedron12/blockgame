using System.Collections.Concurrent;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace EggTimer;

internal enum GameSoundEffect
{
    ArrowLaunch,
    PlayerImpact,
    TowerCollapse
}

internal sealed class GameAudio : IDisposable
{
    private readonly ProceduralAudioProvider _provider = new();
    private readonly WaveOutEvent _output = new() { DesiredLatency = 120, NumberOfBuffers = 3 };

    public GameAudio()
    {
        try
        {
            _output.Init(new SampleToWaveProvider(_provider));
            _output.Play();
        }
        catch
        {
            _output.Dispose();
            throw;
        }
    }

    public void PlayEffect(GameSoundEffect effect) => _provider.PlayEffect(effect);

    public void Dispose()
    {
        _output.Stop();
        _output.Dispose();
    }

    private sealed class ProceduralAudioProvider : ISampleProvider
    {
        private const int SampleRate = 44100;
        private const double Tempo = 108;
        private static readonly int[] BassRoots = [40, 38, 35, 37];
        private static readonly int[] Arpeggio = [0, 7, 12, 7, 3, 7, 10, 7, 0, 7, 14, 7, 3, 7, 10, 7];
        private readonly ConcurrentQueue<GameSoundEffect> _pendingEffects = new();
        private readonly List<EffectVoice> _voices = [];
        private long _samplePosition;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2);

        public void PlayEffect(GameSoundEffect effect) => _pendingEffects.Enqueue(effect);

        public int Read(float[] buffer, int offset, int count)
        {
            while (_pendingEffects.TryDequeue(out var effect))
            {
                _voices.Add(new EffectVoice(effect));
            }

            var end = offset + count;
            for (var index = offset; index < end; index += 2)
            {
                var sample = CreateMusicSample();
                var left = sample * 0.82f;
                var right = sample * 0.78f;

                for (var voiceIndex = _voices.Count - 1; voiceIndex >= 0; voiceIndex--)
                {
                    var effectSample = _voices[voiceIndex].NextSample();
                    left += effectSample;
                    right += effectSample * 0.92f;
                    if (_voices[voiceIndex].Finished)
                    {
                        _voices.RemoveAt(voiceIndex);
                    }
                }

                buffer[index] = Math.Clamp(left, -0.95f, 0.95f);
                if (index + 1 < end)
                {
                    buffer[index + 1] = Math.Clamp(right, -0.95f, 0.95f);
                }
                _samplePosition++;
            }

            return count;
        }

        private float CreateMusicSample()
        {
            var time = _samplePosition / (double)SampleRate;
            var beat = time * Tempo / 60;
            var stepPosition = beat * 2;
            var step = (int)stepPosition % Arpeggio.Length;
            var stepPhase = stepPosition - Math.Floor(stepPosition);
            var beatPhase = beat - Math.Floor(beat);
            var beatIndex = (int)beat % 4;
            var bar = (int)(beat / 4) % BassRoots.Length;
            var root = BassRoots[bar];

            var bassFrequency = MidiFrequency(root);
            var bassEnvelope = 0.72 + 0.28 * Math.Exp(-stepPhase * 3);
            var bass = Math.Sin(2 * Math.PI * bassFrequency * time) * bassEnvelope * 0.055;

            var arpFrequency = MidiFrequency(root + 24 + Arpeggio[step]);
            var arpEnvelope = Math.Exp(-stepPhase * 5);
            var arp = Math.Sin(2 * Math.PI * arpFrequency * time) * arpEnvelope * 0.04;

            var padModulation = 0.72 + 0.28 * Math.Sin(2 * Math.PI * time / 13);
            var pad = (
                Math.Sin(2 * Math.PI * MidiFrequency(root + 24) * time) +
                Math.Sin(2 * Math.PI * MidiFrequency(root + 27) * time) +
                Math.Sin(2 * Math.PI * MidiFrequency(root + 31) * time)) * padModulation * 0.012;

            var kick = 0.0;
            if (beatIndex is 0 or 2)
            {
                var kickEnvelope = Math.Exp(-beatPhase * 18);
                var kickFrequency = 58 - beatPhase * 28;
                kick = Math.Sin(2 * Math.PI * kickFrequency * beatPhase) * kickEnvelope * 0.075;
            }

            var noiseValue = Math.Sin((_samplePosition + 1) * 12.9898) * 43758.5453;
            var noise = (noiseValue - Math.Floor(noiseValue) - 0.5) * Math.Exp(-stepPhase * 38) * 0.012;
            return (float)(bass + arp + pad + kick + noise);
        }

        private static double MidiFrequency(int note) => 440 * Math.Pow(2, (note - 69) / 12.0);
    }

    private sealed class EffectVoice
    {
        private const int SampleRate = 44100;
        private readonly GameSoundEffect _effect;
        private readonly int _durationSamples;
        private int _age;
        private double _phase;
        private double _filteredNoise;
        private uint _noiseState;

        public EffectVoice(GameSoundEffect effect)
        {
            _effect = effect;
            _noiseState = unchecked(0x9E3779B9u ^ ((uint)effect + 1) * 0x85EBCA6Bu);
            _durationSamples = effect switch
            {
                GameSoundEffect.ArrowLaunch => SampleRate / 3,
                GameSoundEffect.PlayerImpact => SampleRate / 4,
                GameSoundEffect.TowerCollapse => SampleRate * 5 / 4,
                _ => SampleRate / 4
            };
        }

        public bool Finished => _age >= _durationSamples;

        public float NextSample()
        {
            var elapsed = _age / (double)SampleRate;
            var progress = _age / (double)_durationSamples;
            var frequency = _effect switch
            {
                GameSoundEffect.ArrowLaunch => 900 - 520 * progress,
                GameSoundEffect.PlayerImpact => 115 - 58 * progress,
                GameSoundEffect.TowerCollapse => 54 - 22 * progress,
                _ => 220
            };
            _phase += 2 * Math.PI * frequency / SampleRate;
            var tone = Math.Sin(_phase);
            var envelope = _effect switch
            {
                GameSoundEffect.ArrowLaunch =>
                    Math.Min(1, elapsed / 0.025) * Math.Pow(1 - progress, 1.7),
                GameSoundEffect.PlayerImpact => Math.Exp(-elapsed * 17),
                GameSoundEffect.TowerCollapse => Math.Exp(-elapsed * 2.8),
                _ => 0
            };
            var noise = NextNoise();
            _filteredNoise += (noise - _filteredNoise) * 0.2;
            var airyNoise = _filteredNoise * 0.55 + (noise - _filteredNoise) * 0.45;
            var sample = _effect switch
            {
                GameSoundEffect.ArrowLaunch => airyNoise * 0.16 * envelope,
                GameSoundEffect.PlayerImpact => (tone * 0.19 + noise * 0.07) * envelope,
                GameSoundEffect.TowerCollapse => (tone * 0.12 + noise * 0.07) * envelope,
                _ => 0
            };

            if (_effect == GameSoundEffect.TowerCollapse)
            {
                sample += Clack(elapsed, 0.08) + Clack(elapsed, 0.26) + Clack(elapsed, 0.51);
            }

            _age++;
            return (float)sample;
        }

        private static double Clack(double time, double start)
        {
            var pulse = Math.Exp(-Math.Abs(time - start) * 45);
            return Math.Sin(2 * Math.PI * 180 * (time - start)) * pulse * 0.07;
        }

        private double NextNoise()
        {
            unchecked
            {
                var value = _noiseState;
                value ^= value << 13;
                value ^= value >> 17;
                value ^= value << 5;
                _noiseState = value;
                return value / (double)uint.MaxValue * 2 - 1;
            }
        }
    }
}
