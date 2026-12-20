using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class AudioManager : MonoBehaviour
{
    public static AudioManager Instance { get; private set; }

    [SerializeField] SfxPlayer _sfx;

    readonly HashSet<string> _warnedIds = new HashSet<string>();

    SoundCatalog _catalog;
    ClipLibrary _clips;

    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        if (transform.parent != null) transform.SetParent(null);
        DontDestroyOnLoad(gameObject);
        Initialize();
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    public SoundHandle Play(string id) => PlayInternal(id, Vector3.zero, null);

    public SoundHandle PlayAt(string id, Vector3 position) => PlayInternal(id, position, null);

    public SoundHandle PlayAttached(string id, Transform target) =>
        target == null ? SoundHandle.None : PlayInternal(id, target.position, target);

    public void Stop(SoundHandle handle)
    {
        if (_sfx != null) _sfx.Stop(handle);
    }

    public void StopAll()
    {
        if (_sfx != null) _sfx.StopAll();
    }

    void Initialize()
    {
        if (_sfx == null)
        {
            Debug.LogError("[AudioManager] SfxPlayer 참조가 없습니다.");
            return;
        }

        _catalog = SoundCatalog.Load();
        _clips = new ClipLibrary();
        ValidateBuses();
    }

    void ValidateBuses()
    {
        var config = _sfx.BusConfig;
        if (config == null)
        {
            Debug.LogError("[AudioManager] SfxPlayer에 AudioBusConfig가 연결되지 않았습니다.");
            return;
        }

        foreach (SoundCategory category in Enum.GetValues(typeof(SoundCategory)))
        {
            if (!config.TryGet(category, out var bus) || bus.Group == null)
                Debug.LogWarning($"[AudioManager] AudioBusConfig에 '{category}' 버스 또는 믹서 그룹이 없습니다.");
        }
    }

    SoundHandle PlayInternal(string id, Vector3 position, Transform follow)
    {
        if (_sfx == null || _catalog == null || _clips == null) return SoundHandle.None;

        if (!_catalog.TryGet(id, out var entry))
        {
            if (_warnedIds.Add(id ?? string.Empty))
                Debug.LogWarning($"[AudioManager] 등록되지 않은 사운드 ID: '{id}'");
            return SoundHandle.None;
        }

        if (entry.Category == SoundCategory.Bgm)
        {
            if (_warnedIds.Add(entry.Id))
                Debug.LogWarning($"[AudioManager] BGM은 SFX 경로로 재생할 수 없습니다: {entry.Id}");
            return SoundHandle.None;
        }

        return _sfx.Play(entry, _clips.Pick(entry), position, follow);
    }
}