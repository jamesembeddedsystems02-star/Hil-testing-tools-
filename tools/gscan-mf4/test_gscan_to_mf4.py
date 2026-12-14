import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

from asammdf import MDF
from numpy.testing import assert_allclose, assert_array_equal


class VirtualMdfTest(unittest.TestCase):
    def test_cli_and_bus_decoder(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            capture, output, dbc = map(root.joinpath, ["demo.gscan", "demo.mf4", "demo.dbc"])
            capture.write_text(json.dumps({"Format": "global-scalar-virtual-can-v1", "Frames": [
                {"Seconds": 0, "EncodedId": 801, "Data": "AQAAAAAAAAA="},
                {"Seconds": 0.075, "EncodedId": 0x80000123, "Data": "AwQ="},
                {"Seconds": 0.123, "EncodedId": 801, "Data": "AgAAAAAAAAA="},
            ]}))
            dbc.write_text('VERSION ""\nNS_ :\nBS_:\nBU_: ECU\nBO_ 801 Demo: 8 ECU\n'
                           ' SG_ Speed : 0|16@1+ (0.1,0) [0|600] "km/h" ECU\n')
            command = [sys.executable, str(Path(__file__).with_name("gscan_to_mf4.py")), "--assume-classic-can", str(capture), str(output)]
            subprocess.run(command, check=True, capture_output=True)
            with MDF(output) as mdf:
                raw = mdf.get("CAN_DataFrame")
                assert_allclose(raw.timestamps, [0, 0.075, 0.123])
                assert_array_equal(raw.samples["CAN_DataFrame.ID"], [801, 0x123, 801])
                assert_array_equal(raw.samples["CAN_DataFrame.IDE"], [0, 1, 0])
                assert_array_equal(raw.samples["CAN_DataFrame.DLC"], [8, 2, 8])
                assert_array_equal(raw.samples["CAN_DataFrame.DataBytes"][1], [3, 4, 0, 0, 0, 0, 0, 0])
                read = mdf.get_bus_signal("CAN", "CAN1.Demo.Speed", dbc)
                assert_allclose(read.samples, [0.1, 0.2])
                assert_allclose(read.timestamps, [0, 0.123])
                with mdf.extract_bus_logging({"CAN": [(dbc, 1)]}) as decoded:
                    assert_allclose(decoded.get("Speed").samples, [0.1, 0.2])
            self.assertNotEqual(subprocess.run(command, capture_output=True).returncode, 0)


if __name__ == "__main__":
    unittest.main()
