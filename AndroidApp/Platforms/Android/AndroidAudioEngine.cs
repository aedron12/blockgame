using System.Collections.Concurrent;
using Android.Media;
using Microsoft.Maui.Storage;

namespace LittleBlocks.Android;

internal enum GameSoundEffect
{
    ArrowLaunch,
    PlayerImpact,
    TowerCollapse
}

internal sealed class AndroidAudioEngine : IDisposable
{
    private readonly ConcurrentQueue<GameSoundEffect> _pendingEffects = new();
    private readonly Dictionary<GameSoundEffect, int> _effectIds = [];
    private SoundPool? _soundPool;
    private MediaPlayer? _music;

    public event Action<string>? Failure;

    public async Task StartAsync()
    {
        if (_music is not null)
        {
            return;
        }

        var musicPath = await CacheAssetAsync("ambient.wav");
        var swishPath = await CacheAssetAsync("arrow_swish.wav");
        var impactPath = await CacheAssetAsync("player_impact.wav");
        var collapsePath = await CacheAssetAsync("tower_collapse.wav");

        SoundPool? soundPool = null;
        MediaPlayer? music = null;
        try
        {
            var attributesBuilder = new AudioAttributes.Builder();
            attributesBuilder.SetUsage(AudioUsageKind.Game);
            attributesBuilder.SetContentType(AudioContentType.Music);
            var attributes = attributesBuilder.Build();
            var soundPoolBuilder = new SoundPool.Builder();
            soundPoolBuilder.SetMaxStreams(8);
            soundPoolBuilder.SetAudioAttributes(attributes);
            var activeSoundPool = soundPoolBuilder.Build()
                ?? throw new InvalidOperationException("Android could not create a sound pool.");
            soundPool = activeSoundPool;

            var loadListener = new SoundPoolLoadListener(3);
            activeSoundPool.SetOnLoadCompleteListener(loadListener);
            var effectIds = new Dictionary<GameSoundEffect, int>
            {
                [GameSoundEffect.ArrowLaunch] = activeSoundPool.Load(swishPath, 1),
                [GameSoundEffect.PlayerImpact] = activeSoundPool.Load(impactPath, 1),
                [GameSoundEffect.TowerCollapse] = activeSoundPool.Load(collapsePath, 1)
            };
            if (effectIds.Values.Any(id => id <= 0))
            {
                throw new InvalidOperationException("Android could not load one or more sound effects.");
            }

            foreach (var id in effectIds.Values)
            {
                loadListener.Add(id);
            }

            await loadListener.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            activeSoundPool.SetOnLoadCompleteListener(null);

            music = new MediaPlayer();
            music.SetAudioAttributes(attributes);
            music.SetDataSource(musicPath);
            music.Looping = true;
            music.SetVolume(1, 1);
            music.Prepare();
            music.Start();

            _effectIds.Clear();
            foreach (var (effect, id) in effectIds)
            {
                _effectIds.Add(effect, id);
            }

            _soundPool = soundPool;
            _music = music;
            soundPool = null;
            music = null;

            while (_pendingEffects.TryDequeue(out var effect))
            {
                PlayEffect(effect);
            }
        }
        catch (IOException exception)
        {
            Release(soundPool, music);
            throw new InvalidOperationException("Android could not read the bundled audio files.", exception);
        }
        catch (Java.IO.IOException exception)
        {
            Release(soundPool, music);
            throw new InvalidOperationException("Android could not prepare the background music.", exception);
        }
        catch (TimeoutException exception)
        {
            Release(soundPool, music);
            throw new InvalidOperationException("Android took too long to load the sound effects.", exception);
        }
        catch (InvalidOperationException)
        {
            Release(soundPool, music);
            throw;
        }
        catch (Java.Lang.IllegalArgumentException exception)
        {
            Release(soundPool, music);
            throw new InvalidOperationException("Android rejected the audio configuration.", exception);
        }
        catch (Java.Lang.IllegalStateException exception)
        {
            Release(soundPool, music);
            throw new InvalidOperationException("Android could not start audio playback.", exception);
        }
    }

    public void PlayEffect(GameSoundEffect effect)
    {
        if (_soundPool is null || !_effectIds.TryGetValue(effect, out var soundId))
        {
            _pendingEffects.Enqueue(effect);
            return;
        }

        try
        {
            if (_soundPool.Play(soundId, 1, 1, 1, 0, 1) == 0)
            {
                Failure?.Invoke($"Android could not play the {effect} sound.");
            }
        }
        catch (Java.Lang.IllegalStateException exception)
        {
            Failure?.Invoke($"Android sound playback failed: {exception.Message}");
        }
    }

    public void Stop()
    {
        var music = _music;
        var soundPool = _soundPool;
        _music = null;
        _soundPool = null;
        _effectIds.Clear();
        while (_pendingEffects.TryDequeue(out _))
        {
        }

        if (music is not null)
        {
            try
            {
                music.Stop();
            }
            catch (Java.Lang.IllegalStateException exception)
            {
                Failure?.Invoke($"Android music playback stopped unexpectedly: {exception.Message}");
            }
            finally
            {
                music.Release();
                music.Dispose();
            }
        }

        if (soundPool is not null)
        {
            soundPool.Release();
            soundPool.Dispose();
        }
    }

    public void Dispose() => Stop();

    private static async Task<string> CacheAssetAsync(string fileName)
    {
        var path = Path.Combine(FileSystem.Current.CacheDirectory, fileName);
        await using var source = await FileSystem.Current.OpenAppPackageFileAsync(fileName);
        await using var destination = File.Create(path);
        await source.CopyToAsync(destination);
        return path;
    }

    private static void Release(SoundPool? soundPool, MediaPlayer? music)
    {
        if (music is not null)
        {
            music.Release();
            music.Dispose();
        }

        if (soundPool is not null)
        {
            soundPool.Release();
            soundPool.Dispose();
        }
    }

    private sealed class SoundPoolLoadListener(int expectedLoads) : Java.Lang.Object, SoundPool.IOnLoadCompleteListener
    {
        private readonly object _gate = new();
        private readonly HashSet<int> _pending = [];
        private readonly Dictionary<int, int> _completedBeforeRegistration = [];
        private readonly TaskCompletionSource<bool> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _remaining = expectedLoads;

        public Task<bool> Completion => _completion.Task;

        public void Add(int sampleId)
        {
            lock (_gate)
            {
                if (_completedBeforeRegistration.Remove(sampleId, out var status))
                {
                    RecordCompletion(status);
                }
                else
                {
                    _pending.Add(sampleId);
                }
            }
        }

        public void OnLoadComplete(SoundPool? soundPool, int sampleId, int status)
        {
            lock (_gate)
            {
                if (_pending.Remove(sampleId))
                {
                    RecordCompletion(status);
                }
                else
                {
                    _completedBeforeRegistration[sampleId] = status;
                }
            }
        }

        private void RecordCompletion(int status)
        {
            if (status != 0)
            {
                _completion.TrySetException(
                    new InvalidOperationException($"Android failed to decode a sound effect (status {status})."));
                return;
            }

            _remaining--;
            if (_remaining == 0)
            {
                _completion.TrySetResult(true);
            }
        }
    }
}
