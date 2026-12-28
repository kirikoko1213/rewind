using System.IO;

namespace Rewind.Pc;

internal sealed class RollbackSession
{
    // One slot for the frame being stepped, plus the maximum number of speculative frames.
    private const int PredictionWindow = 8;
    private const uint StateCheckInterval = 300;

    internal delegate int StepFrame(uint frame, ushort first, ushort second, short[] samples, bool present);

    private sealed class Frame(int audioCapacity)
    {
        public byte[] State = [];
        public int StateSize;
        public ushort Local;
        public ushort Remote;
        public ushort UsedRemote;
        public readonly short[] Audio = new short[audioCapacity];
        public int AudioCount;
    }

    private readonly Action<uint, bool>? syncStatus;
    private readonly EmulatorCore core;
    private readonly GameLink link;
    private readonly bool host;
    private readonly StepFrame step;
    private readonly SdlAudio? audio;
    private readonly Frame[] history = new Frame[PredictionWindow + 1];

    // All three counters refer to the next frame at their respective boundary.
    private uint simulated;
    private uint received;
    private uint confirmed;
    private ushort lastConfirmedRemote;

    public RollbackSession(EmulatorCore core, GameLink link, bool host, StepFrame step, SdlAudio? audio,
        Action<uint, bool>? syncStatus = null)
    {
        this.core = core;
        this.link = link;
        this.host = host;
        this.step = step;
        this.audio = audio;
        this.syncStatus = syncStatus;
        EmulatorCore.SetNetplay(true);
        for (var i = 0; i < history.Length; i++)
            history[i] = new Frame(core.Info.AudioCapacity);
        CheckState();
    }

    public void Advance(ushort local)
    {
        var current = At(simulated);
        current.Local = local;
        link.SendInput(simulated, local);

        while (received <= simulated)
        {
            if (simulated - received >= PredictionWindow)
                At(received).Remote = link.ReceiveInput(received);
            else if (link.TryReceiveInput(received, out var input))
                At(received).Remote = input;
            else
                break;
            received++;
        }

        Reconcile(presentLast: false);
        Simulate(simulated, lastConfirmedRemote, present: true);
        simulated++;
        ConfirmFrames();

        if (simulated % StateCheckInterval != 0)
            return;

        // Both peers send all earlier inputs before the checkpoint hash on the same TCP stream.
        while (received < simulated)
        {
            At(received).Remote = link.ReceiveInput(received);
            received++;
        }
        Reconcile(presentLast: true);
        CheckState();
    }

    private Frame At(uint frame) => history[frame % (uint)history.Length];

    private void Reconcile(bool presentLast)
    {
        var ready = Math.Min(received, simulated);
        var firstMismatch = confirmed;
        while (firstMismatch < ready && At(firstMismatch).Remote == At(firstMismatch).UsedRemote)
            firstMismatch++;

        if (firstMismatch < ready)
        {
            var start = At(firstMismatch);
            if (!core.RestoreState(start.State.AsSpan(0, start.StateSize)))
                throw new InvalidDataException($"无法恢复第 {firstMismatch} 帧的模拟状态，联机已结束。");

            var predicted = lastConfirmedRemote;
            for (var index = firstMismatch; index < simulated; index++)
            {
                // A mismatch is only possible on a frame whose authoritative input is now known.
                // Later speculative frames hold the most recent corrected remote input.
                predicted = Simulate(index, predicted, presentLast && index == simulated - 1);
            }
        }

        ConfirmFrames();
    }

    private ushort Simulate(uint index, ushort predicted, bool present)
    {
        var frame = At(index);
        var remote = index < received ? frame.Remote : predicted;
        if (index >= received)
        {
            var size = core.StateSize;
            if (frame.State.Length < size)
                frame.State = new byte[size];
            var snapshot = frame.State.AsSpan(0, size);
            snapshot.Clear();
            if (size == 0 || !core.WriteState(snapshot))
                throw new InvalidDataException($"无法记录第 {index} 帧的模拟状态，联机已结束。");
            frame.StateSize = size;
        }

        frame.UsedRemote = remote;
        frame.AudioCount = host
            ? step(index, frame.Local, remote, frame.Audio, present)
            : step(index, remote, frame.Local, frame.Audio, present);
        return remote;
    }

    private void ConfirmFrames()
    {
        while (confirmed < Math.Min(received, simulated))
        {
            var frame = At(confirmed++);
            audio?.Submit(frame.Audio, frame.AudioCount);
            lastConfirmedRemote = frame.Remote;
        }
    }

    private void CheckState()
    {
        var state = core.CaptureSyncState() ??
            throw new InvalidDataException("核心无法生成联机所需的即时档，请检查 ROM 和 BIOS 文件。");
        if (link.StateMatches(simulated, state))
            return;

        // No predicted frames remain at this barrier. Neither side can send
        // more inputs until both agree on the restored checkpoint.
        syncStatus?.Invoke(simulated, false);
        audio?.Clear();
        var snapshot = host ? core.CaptureState() ??
            throw new InvalidDataException("房主无法生成同步存档。") : null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            byte[]? verification = state;
            if (host)
            {
                link.SendSnapshot(simulated, snapshot!);
            }
            else
            {
                var receivedState = link.ReceiveSnapshot(simulated, core.StateSize);
                verification = receivedState is not null && core.RestoreState(receivedState)
                    ? core.CaptureSyncState() : null;
            }
            if (!link.StateMatches(simulated, verification))
                continue;

            foreach (var slot in history)
            {
                slot.StateSize = slot.AudioCount = 0;
                slot.Local = slot.Remote = slot.UsedRemote = 0;
            }
            lastConfirmedRemote = 0;
            syncStatus?.Invoke(simulated, true);
            return;
        }
        throw new InvalidDataException($"第 {simulated} 帧连续 3 次同步失败，联机已结束。");
    }
}
