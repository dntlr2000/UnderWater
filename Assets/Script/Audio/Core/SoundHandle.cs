public readonly struct SoundHandle
{
    public static readonly SoundHandle None = default;

    public readonly int Slot;
    public readonly int Version;

    public SoundHandle(int slot, int version)
    {
        Slot = slot;
        Version = version;
    }

    public bool IsValid => Version != 0;
}