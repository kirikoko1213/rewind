namespace Rewind.Pc;

// Simulation thread only. Reuse the ring buffers, including after loading a quick save.
internal sealed class RewindHistory(EmulatorCore core)
{
    internal readonly record struct Snapshot(uint Frame, ushort First, ushort Second);
    private const int Budget = 96 * 1024 * 1024;
    private (byte[] Data, Snapshot Info)[] slots = [];
    private int next;
    private int count;
    private int stateSize;
    public bool Available { get; private set; } = true;

    public void Clear() => count = next = 0;

    public void Record(uint frame, ushort first, ushort second)
    {
        if (!Available) return;
        int size = core.StateSize;
        if (size <= 0 || size > Budget)
        {
            Available = false;
            return;
        }
        if (size != stateSize)
        {
            stateSize = size;
            slots = new (byte[], Snapshot)[Math.Min(300, Budget / size)];
            Clear();
        }
        ref var slot = ref slots[next];
        slot.Data ??= new byte[size];
        if (!core.WriteState(slot.Data))
        {
            Clear();
            Available = false;
            return;
        }
        slot.Info = new(frame, first, second);
        next = (next + 1) % slots.Length;
        count = Math.Min(count + 1, slots.Length);
    }

    public bool TryRestore(out Snapshot snapshot)
    {
        snapshot = default;
        if (count == 0) return false;
        next = (next + slots.Length - 1) % slots.Length;
        if (!core.RestoreState(slots[next].Data))
        {
            Clear();
            Available = false;
            return false;
        }
        count--;
        snapshot = slots[next].Info;
        return true;
    }
}
