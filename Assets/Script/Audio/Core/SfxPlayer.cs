using System.Collections.Generic;
using UnityEngine;

public sealed class SfxPlayer : MonoBehaviour
{
    sealed class Voice
    {
        public AudioSource Source;
        public SoundEntry Entry;
        public Transform Follow;
        public bool HasFollow;
        public int Version;
        public bool InUse;
    }

    [SerializeField] AudioBusConfig _busConfig;
    [SerializeField, Min(1)] int _poolSize = 48;

    public AudioBusConfig BusConfig => _busConfig;

    readonly List<Voice> _voices = new();
    readonly Dictionary<int, float> _lastPlayTime = new();
    readonly Dictionary<SoundCategory, int> _activeCount = new();
    int _versionSeed;

    void Awake()
    {
        for (int i = 0; i < _poolSize; i++)
        {
            var go = new GameObject($"Voice_{i}");
            go.transform.SetParent(transform, false);
            var src = go.AddComponent<AudioSource>();
            src.playOnAwake = false;
            _voices.Add(new Voice { Source = src });
        }
    }

    public SoundHandle Play(SoundEntry entry, AudioClip clip, Vector3 position, Transform follow)
    {
        if (entry == null || clip == null || _busConfig == null) return SoundHandle.None;
        if (!_busConfig.TryGet(entry.Category, out var bus)) return SoundHandle.None;
        if (IsCoolingDown(entry)) return SoundHandle.None;

        var voice = Acquire(entry, bus.MaxVoices);
        if (voice == null) return SoundHandle.None;

        Configure(voice, entry, clip, bus, position, follow);
        voice.Source.Play();
        _lastPlayTime[entry.Hash] = Time.unscaledTime;
        Increment(entry.Category, 1);
        return new SoundHandle(_voices.IndexOf(voice), voice.Version);
    }

    public void Stop(SoundHandle handle)
    {
        if (!TryResolve(handle, out var voice)) return;
        Release(voice);
    }

    public void StopAll()
    {
        foreach (var v in _voices)
            if (v.InUse) Release(v);
    }

    void Update()
    {
        foreach (var v in _voices)
        {
            if (!v.InUse) continue;

            if (v.HasFollow)
            {
                if (v.Follow == null) { Release(v); continue; }
                v.Source.transform.position = v.Follow.position;
            }

            if (!v.Source.isPlaying) Release(v);
        }
    }

    bool IsCoolingDown(SoundEntry entry) =>
        entry.Cooldown > 0f &&
        _lastPlayTime.TryGetValue(entry.Hash, out var last) &&
        Time.unscaledTime - last < entry.Cooldown;

    Voice Acquire(SoundEntry entry, int categoryCap)
    {
        _activeCount.TryGetValue(entry.Category, out var active);
        if (active >= categoryCap)
            return StealLowest(entry, entry.Category);

        foreach (var v in _voices)
            if (!v.InUse) return v;

        return StealLowest(entry, null);
    }

    Voice StealLowest(SoundEntry incoming, SoundCategory? onlyCategory)
    {
        Voice target = null;
        foreach (var v in _voices)
        {
            if (!v.InUse) continue;
            if (onlyCategory.HasValue && v.Entry.Category != onlyCategory.Value) continue;
            if (target == null || v.Entry.Priority < target.Entry.Priority) target = v;
        }

        if (target == null || target.Entry.Priority >= incoming.Priority) return null;
        Release(target);
        return target;
    }

    void Configure(Voice voice, SoundEntry entry, AudioClip clip, AudioBusConfig.Bus bus, Vector3 position, Transform follow)
    {
        var src = voice.Source;
        src.transform.position = follow != null ? follow.position : position;
        src.clip = clip;
        src.outputAudioMixerGroup = bus.Group;
        src.volume = entry.Volume;
        src.pitch = Random.Range(entry.PitchMin, Mathf.Max(entry.PitchMin, entry.PitchMax));
        src.loop = entry.Loop;
        src.spatialBlend = entry.Spatial ? 1f : 0f;
        src.rolloffMode = AudioRolloffMode.Logarithmic;
        src.minDistance = entry.MinDistance;
        src.maxDistance = Mathf.Max(entry.MinDistance, entry.MaxDistance);

        voice.Entry = entry;
        voice.Follow = follow;
        voice.HasFollow = follow != null;
        voice.Version = ++_versionSeed;
        voice.InUse = true;
    }

    void Release(Voice voice)
    {
        if (!voice.InUse) return;
        voice.Source.Stop();
        voice.Source.clip = null;
        voice.InUse = false;
        voice.Follow = null;
        voice.HasFollow = false;
        Increment(voice.Entry.Category, -1);
        voice.Entry = null;
    }

    bool TryResolve(SoundHandle handle, out Voice voice)
    {
        voice = null;
        if (!handle.IsValid || handle.Slot < 0 || handle.Slot >= _voices.Count) return false;
        var v = _voices[handle.Slot];
        if (!v.InUse || v.Version != handle.Version) return false;
        voice = v;
        return true;
    }

    void Increment(SoundCategory category, int delta)
    {
        _activeCount.TryGetValue(category, out var count);
        _activeCount[category] = Mathf.Max(0, count + delta);
    }
}