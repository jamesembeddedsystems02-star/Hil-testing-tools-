"""Optional offline conversion of a native virtual CAN capture to MDF 4.10."""
import argparse
import base64
import binascii
import json
import math
from pathlib import Path

import numpy as np
from asammdf import MDF, Signal, Source
from asammdf.blocks import v4_constants as v4


def convert(src: Path, dst: Path) -> None:
    if dst.suffix.lower() != ".mf4" or dst.exists() or dst.is_symlink():
        raise ValueError("output must be a new .mf4 file")
    with src.open("rb") as stream:
        raw = stream.read(2_000_001)
    if len(raw) > 2_000_000:
        raise ValueError("capture exceeds 2 MB")
    capture = json.loads(raw)
    if not isinstance(capture, dict) or capture.get("Format") != "global-scalar-virtual-can-v1":
        raise ValueError("expected a v1 native virtual CAN capture")
    frames = capture.get("Frames")
    if not isinstance(frames, list) or not 1 <= len(frames) <= 5000:
        raise ValueError("expected 1–5000 captured frames")
    dt = [(f"CAN_DataFrame.{name}", kind) for name, kind in (
        ("BusChannel", "u1"), ("ID", "<u4"), ("IDE", "u1"),
        ("DLC", "u1"), ("DataLength", "u1"))]
    records = np.zeros(len(frames), dtype=dt + [("CAN_DataFrame.DataBytes", "u1", (8,))])
    times = np.empty(len(frames), dtype="<f8")
    last = 0.0
    for i, frame in enumerate(frames):
        if not isinstance(frame, dict):
            raise ValueError(f"frame {i + 1}: invalid record")
        timestamp = frame.get("Seconds")
        encoded = frame.get("EncodedId")
        payload = frame.get("Data")
        if type(timestamp) not in (int, float) or not last <= timestamp <= 86400 or not math.isfinite(timestamp):
            raise ValueError(f"frame {i + 1}: invalid or out-of-order timestamp")
        if type(encoded) is not int or not 0 <= encoded <= 0xFFFFFFFF or encoded & 0x60000000:
            raise ValueError(f"frame {i + 1}: invalid encoded arbitration ID")
        extended = bool(encoded & 0x80000000)
        arbitration_id = encoded & 0x1FFFFFFF
        if not extended and arbitration_id > 0x7FF:
            raise ValueError(f"frame {i + 1}: standard ID exceeds 11 bits")
        if not isinstance(payload, str):
            raise ValueError(f"frame {i + 1}: expected Base64 payload")
        data = base64.b64decode(payload, validate=True)
        if len(data) > 8:
            raise ValueError(f"frame {i + 1}: this converter supports classic CAN payloads only (0–8 bytes)")
        records[i] = (1, arbitration_id, extended, len(data), len(data), list(data) + [0] * (8 - len(data)))
        times[i] = last = timestamp

    source = Source("Virtual CAN 1", "CAN1", "Offline virtual capture", v4.SOURCE_BUS, v4.BUS_TYPE_CAN)
    with MDF(version="4.10") as mdf:
        mdf.append([Signal(records, times, name="CAN_DataFrame", source=source)])
        # Write to an exclusive handle so an existing file is never overwritten.
        with dst.open("xb+") as output:
            mdf.save(output)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assume-classic-can", action="store_true", required=True,
                        help="confirm short native frames are known to be classic CAN")
    parser.add_argument("capture", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        convert(args.capture, args.output)
    except (ValueError, OSError, binascii.Error) as err:
        parser.exit(1, f"{err}\n")


if __name__ == "__main__":
    main()
