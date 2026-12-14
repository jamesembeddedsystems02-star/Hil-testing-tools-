"""Compare the exported A2L with the virtual registry via independent pyA2L."""
import argparse
import hashlib
import json
from pathlib import Path

from pya2l import import_a2l, model


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("a2l", type=Path)
    cli.add_argument("expected_json", type=Path)
    args = cli.parse_args()
    if not args.a2l.read_bytes().startswith(b"\xef\xbb\xbf"):
        raise AssertionError("Expected UTF-8 BOM")
    expected = json.loads(args.expected_json.read_text(encoding="utf-8"))
    db = import_a2l(str(args.a2l), in_memory=True, encoding="utf-8", progress_bar=False)
    measures = db.query(model.Measurement).all()
    chars = db.query(model.Characteristic).all()
    compu = {row.name: row for row in db.query(model.CompuMethod).all()}
    layouts = {row.name for row in db.query(model.RecordLayout).all()}
    actual = {row.name: row for row in measures + chars}
    assert len(actual) == len(measures) + len(chars) == len(expected)
    assert set(compu) == {row.conversion for row in actual.values()}
    for variable in expected:
        key = "Var_" + hashlib.sha256(variable["Path"].encode()).hexdigest().upper()
        row = actual[key]
        assert row.longIdentifier == f'{variable["Path"]} ({variable["Kind"]}, virtual only): {variable["Description"]}'
        assert (row.lowerLimit, row.upperLimit) == (variable["Min"], variable["Max"])
        assert compu[row.conversion].unit == variable["Unit"]
        assert compu[row.conversion].conversionType == "IDENTICAL"
        if variable["Kind"] == "Parameter":
            assert isinstance(row, model.Characteristic)
            assert (row.address, row.type, row.deposit) == (0, "VALUE", "VirtualDouble")
            assert row.read_only is True and row.deposit in layouts
        else:
            assert isinstance(row, model.Measurement)
            assert row.datatype == "FLOAT64_IEEE" and row.ecu_address is None
    print(f"Verified {len(measures)} measurements, {len(chars)} characteristics and {len(compu)} conversion methods.")


if __name__ == "__main__":
    main()
