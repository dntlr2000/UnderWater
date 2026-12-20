using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

[CreateAssetMenu(menuName = "Overflown/Audio/Bus Config")]
public sealed class AudioBusConfig : ScriptableObject
{
    [Serializable]
    public struct Bus
    {
        public SoundCategory Category;
        public AudioMixerGroup Group;
        public string VolumeParam;
        [Min(1)] public int MaxVoices;
    }

    [SerializeField] AudioMixer _mixer;
    [SerializeField] string _masterVolumeParam;
    [SerializeField] Bus[] _buses;

    Dictionary<SoundCategory, Bus> _map;

    public AudioMixer Mixer => _mixer;
    public string MasterVolumeParam => _masterVolumeParam;
    public IReadOnlyList<Bus> Buses => _buses;

    public bool TryGet(SoundCategory category, out Bus bus)
    {
        if (_map == null)
        {
            _map = new Dictionary<SoundCategory, Bus>();
            if (_buses != null)
                foreach (var b in _buses) _map[b.Category] = b;
        }
        return _map.TryGetValue(category, out bus);
    }
}