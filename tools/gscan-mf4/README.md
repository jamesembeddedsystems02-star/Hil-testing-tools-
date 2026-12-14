# Optional virtual CAN bus-log converter
Save a native capture (.gscan) from Bus Manager. Using Python 3.12 in an isolated environment:
```sh
python -m pip install -r requirements.txt
python gscan_to_mf4.py --assume-classic-can demo.gscan demo.mf4
python -m unittest -v
```
This creates a separate MDF 4.10 file with a structured CAN_DataFrame bus event group for CAN1. It stores relative capture seconds, standard/extended IDs, byte lengths and payloads. Supply the original DBC separately when decoding with asammdf. Existing output is never overwritten.
   
Confirm that the capture is known to contain only classic CAN frames. Only classic-size data frames (0–8 bytes) are accepted. Longer FD payloads are rejected; the native capture does not identify short FD frames distinctly, and short payloads are represented as classic data frames. No remote/error frames, hardware, scalar synchronization, or vendor interoperability certification is included. The regression verifies asammdf's CAN bus readers against both raw frames and DBC-decoded values.
