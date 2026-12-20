using System.Collections.Generic;
using UnityEngine;

public sealed class ClipLibrary
{
    readonly Dictionary<string, AudioClip> _cache = new Dictionary<string, AudioClip>();
    readonly HashSet<string> _missing = new HashSet<string>();
    readonly Dictionary<int, int> _lastIndex = new Dictionary<int, int>();

    public AudioClip Pick(SoundEntry entry)
    {
        if (entry == null || entry.ClipPaths == null || entry.ClipPaths.Length == 0) return null;

        var paths = entry.ClipPaths;
        if (paths.Length == 1) return Get(paths[0]);

        _lastIndex.TryGetValue(entry.Hash, out var last);
        var start = Random.Range(0, paths.Length);
        if (start == last) start = (start + 1) % paths.Length;

        for (int i = 0; i < paths.Length; i++)
        {
            var index = (start + i) % paths.Length;
            var clip = Get(paths[index]);
            if (clip == null) continue;

            _lastIndex[entry.Hash] = index;
            return clip;
        }
        return null;
    }

    public AudioClip Get(string path)
    {
        if (string.IsNullOrEmpty(path) || _missing.Contains(path)) return null;
        if (_cache.TryGetValue(path, out var cached)) return cached;

        var clip = Resources.Load<AudioClip>(path);
        if (clip == null)
        {
            _missing.Add(path);
            Debug.LogError($"[ClipLibrary] 클립 없음: Resources/{path}");
            return null;
        }

        _cache[path] = clip;
        return clip;
    }

    public void Preload(IEnumerable<SoundEntry> entries)
    {
        if (entries == null) return;

        foreach (var entry in entries)
        {
            if (entry?.ClipPaths == null) continue;
            foreach (var path in entry.ClipPaths) Get(path);
        }
    }

    public void Clear()
    {
        _cache.Clear();
        _missing.Clear();
        _lastIndex.Clear();
    }
}