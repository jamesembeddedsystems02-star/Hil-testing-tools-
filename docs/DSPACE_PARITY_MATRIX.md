# dSPACE workflow acceptance matrix

The target is equivalent user workflows where they can be independently
verified. Three kinds of evidence are tracked separately: virtual workflow
tests, interoperable file tests against an independent implementation, and
physical bench tests. A virtual pass is not a hardware or vendor-conformance
pass. The entries below describe the proposed changes relative to Build 41.

| Issue | Demonstrated virtual workflow or format scope | Still required |
| --- | --- | --- |
| [#23](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/23) | Build 41 passed TC-BUS-08 with single-selector DBC, branch switching, trace, mapping, and overrides. | Nested and extended multiplex layouts are unsupported. |
| [#24](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/24) | Read-only LIN LDF preview for the documented subset, with nominal schedules. | AUTOSAR ARXML import; virtual LIN playback and full LIN schedule/baud/error-model interoperability. |
| [#25](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/25) | Build 41 keeps the sample-specific alive counter. | Imported-matrix E2E profiles, counter/CRC verification, and secured messages. |
| [#26](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/26) | Native virtual CAN capture and replay through the virtual receiver. | Synchronized ASAM MDF bus event groups such as CAN_DataFrame, verified with an independent reader. |
| [#27](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/27) | A2L export describes internal scalar model variables, with no real ECU addresses. | A2L import, XCP binding, and schema-validated CDF exchange. |
| [#28](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/28) | Internal model variable access remains available. | Protocol-backed virtual ECU, XCP calibration/DAQ, and documented UDS/ODX diagnostics. |
| [#29](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/29) | Built-in virtual ACC plant and controller. | Trusted FMI 2.0/3.0 FMU co-simulation, reference outputs, and typed Configuration port mapping. |
| [#30](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/30) | Configure periodic virtual observer releases with millisecond period/offset and inspect their counts/timestamps. | Multi-rate model task execution and real target timing. The virtual plant integration remains at 20 ms. |
| [#31](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/31) | Native lead-gap conditions, time/threshold evidence, and reference-bench parameter sweeps. | Validate OpenDRIVE geometry and lane exchange and OpenSCENARIO XML with independent tools. |
| [#32](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/32) | Project aliases, trigger capture, and native sampled waveforms. | ASAM XIL/MAPort interoperability, single-step debugging, parallel execution, and virtual pin/EES work. |
| [#33](https://github.com/jamesembeddedsystems02-star/Hil-testing-tools-/issues/33) | Plot styles, XY and sample-index plots, and multistate display. | Signal Editor workspace, multiple recorder rasters, advanced docking, multi-experiment projects, and remaining motion/guided exercises. |

Vendor behavior references: [ConfigurationDesk][cfg], [AutomationDesk][aut],
[ControlDesk][ctl], and [ASM OpenX][openx]. The independent format reference for
bus logging is [ASAM MDF][mdf]. In real bench acceptance, record the licensed
tool and driver versions, hardware targets, wiring and signal maps, safe-stop
behavior, timestamps, and independently replayable verdict evidence.

[cfg]: https://www.dspace.com/en/pub/home/products/sw/impsw/configurationdesk.cfm
[aut]: https://www.dspace.com/en/ltd/home/products/sw/test_automation_software/automationdesk.cfm
[ctl]: https://www.dspace.com/en/inc/home/products/sw/experimentandvisualization/controldesk.cfm
[openx]: https://www.dspace.com/en/inc/home/products/sw/automotive_simulation_models/produkte_asm/asm-openx.cfm
[mdf]: https://www.asam.net/standards/detail/mdf/wiki/
