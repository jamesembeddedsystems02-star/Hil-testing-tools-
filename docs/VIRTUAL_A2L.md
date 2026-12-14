# Export virtual variable descriptions as A2L

In the Windows application, select **Measurement → Calibration → Export virtual A2L**. Choose a filename; no running simulation or data recording is needed. The file describes the in-process variable registry, not captured values or calibration settings.

- A scalar registry parameter becomes a `CHARACTERISTIC VALUE`; other entries, including writable virtual inputs, are described as `MEASUREMENT` records. The original registry path and kind remain visible in the long identifier.
- Limits and units come from the registry. The model supplies physical values already, so `COMPU_METHOD` conversions are identity conversions.
- This is an ASAP2 1.7.1 metadata export (UTF-8 with BOM), **not an ECU descriptor or XCP setup**. Measurements have no `ECU_ADDRESS`. The mandatory address field in each characteristic uses `0x0` solely as a placeholder and the characteristic is marked `READ_ONLY`. Do not connect a tool to a physical ECU with this file.
- A2L import into the workbench, linker/symbol addresses, ECU calibration access, and ASAM CDF import/export are not implemented. The calibration data-set commands still use native JSON. Issue #27 remains open for the missing import and CDF work.

## Repeat the independent parser check

Use a .NET 10 SDK and Python 3.12 with [pyA2L](https://github.com/christoph2/pyA2L) in a disposable environment.

```sh
dotnet run --project tests/Hil.SmokeTests -c Release -- --export-virtual-a2l virtual-bench.a2l expected-registry.json
python -m pip install pya2ldb==1.0.360
python tests/interop/check_virtual_a2l.py virtual-bench.a2l expected-registry.json
```

The independent parser check compares every exported record's category, path, description, limits, identity conversion and unit with the registry, and verifies the absence of usable addresses. Specify UTF-8 when importing in pyA2L; its default encoding is Latin-1. Parser acceptance demonstrates metadata readability only, not commercial tool or physical ECU compatibility. See [ASAM MCD-2 MC](https://www.asam.net/standards/detail/mcd-2-mc/).

