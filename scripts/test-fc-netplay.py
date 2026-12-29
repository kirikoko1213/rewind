"""Run after pc/build.ps1: python scripts/test-fc-netplay.py target.nes [previous.nes ...].

Compare the complete rollback state after cold and warm starts in the same
process. Use local cartridges only; no ROMs or saves are written.
"""
import argparse
import ctypes as c
import random
from pathlib import Path


class Video(c.Structure):
    _fields_ = [(name, c.c_uint32) for name in ("width", "height", "audio", "pixels")] + [
        (name, c.c_double) for name in ("fps", "rate", "aspect")]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target", type=Path)
    parser.add_argument("previous", type=Path, nargs="*")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    core = c.CDLL(str(root / "pc/build/rewind-win-x64/rewind_native.dll"))
    core.rewind_open.argtypes = [c.c_void_p, c.c_size_t, c.POINTER(Video)]
    core.rewind_frame.argtypes = [c.c_uint16, c.c_uint16, c.c_void_p, c.c_void_p, c.c_void_p]
    core.rewind_frame.restype = core.rewind_storage_size.restype = c.c_size_t
    core.rewind_storage_read.argtypes = [c.c_int, c.c_void_p, c.c_size_t]

    core.rewind_storage_write.argtypes = core.rewind_storage_read.argtypes

    def snapshot():
        buf = c.create_string_buffer(core.rewind_storage_size(1))
        if not core.rewind_storage_read(1, buf, len(buf)):
            raise RuntimeError("Cannot capture rollback state")
        return buf.raw

    def run(path, frames, online, replay=False):
        rom = path.read_bytes()
        video = Video()
        core.rewind_set_netplay(int(online))
        if not core.rewind_open(rom, len(rom), c.byref(video)):
            raise RuntimeError(f"Cannot open {path}")
        try:
            audio = (c.c_int16 * video.audio)()
            info = (c.c_uint32 * 4)()
            states = {}
            for frame in range(frames + 1):
                if online and frame % 300 == 0:
                    states[frame] = snapshot()
                if replay:
                    check_replay(audio, info)
                    break
                if frame < frames:
                    core.rewind_frame(1, 0, None, audio, info)
            return states
        finally:
            core.rewind_close()

    def check_replay(audio, info):
        # Exercise the DMC sample buffer during gameplay, including the 1800-frame
        # checkpoint. A discarded future must never change the corrected frame.
        rng = random.Random(1)

        def step(first, second):
            size = core.rewind_frame(first, second, None, audio, info)
            return audio[:size]

        def restore(state):
            if not core.rewind_storage_write(1, state, len(state)):
                raise RuntimeError("Cannot restore rollback state")

        for frame in range(3600):
            first = 8 if frame % 30 == 1 else 0
            second = 0
            if frame >= 300:
                first = 130 | (256 if frame % 55 < 10 else 0) | (8 if frame % 300 == 1 else 0)
                second = int(frame % 9 < 4)
            if frame % 5:
                step(first, second)
                continue
            start = snapshot()
            expected_audio = step(first, second)
            expected_state = snapshot()
            restore(start)
            for _ in range(rng.randint(1, 8)):
                step(rng.randrange(1024), rng.randrange(1024))
            restore(start)
            actual_audio = step(first, second)
            if snapshot() != expected_state or actual_audio != expected_audio:
                raise AssertionError(f"Rollback changed state or audio at frame {frame}")
        print("PASS: 720 rollback comparisons over 3600 frames")

    cold = run(args.target, 600, True)
    run(args.target, 3600, True, replay=True)
    for previous in [args.target, *args.previous]:
        for duration in (1, 32, 85, 300, 317, 423, 600, 1200):
            run(previous, duration, False)
            warm = run(args.target, 600, True)
            for frame, expected in cold.items():
                if warm[frame] != expected:
                    raise AssertionError(f"Frame {frame} differs after {previous} ({duration} frames)")
        print(f"PASS: {previous} -> {args.target.name}, checkpoints 0/300/600")


if __name__ == "__main__":
    main()
