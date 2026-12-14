# Configurable virtual transmit alive counters

Import a DBC with cyclic messages, then open **Bus Manager → Alive counters**. Select a qualified **Message/Signal** and confirm the DBC bit width. **Apply counter** replaces any previous counter on that message. Save the HIL project to keep the selection. A replacement DBC clears selections; configure them again on the new matrix.

One 1–16 bit unsigned, unscaled, unconditional integer signal is supported per cyclic message. If the DBC specifies limits, they must cover the full counter range. The width must match the signal exactly. Multiplex selectors and branches cannot be counters. Remove any ModelToBus mapping on the signal first. The generator owns the field and takes precedence over signal manipulation while configured; unrelated signals retain their normal behavior.

The first emitted frame has raw value zero; the field advances once per emitted frame and wraps modulo 2^width. Disabled/suppressed/skipped slots do not consume a value. Reset, reopen or change of counter configuration restarts the affected counter at zero. Old projects retain the prior hard-coded counter for the bundled radar sample until an explicit counter configuration is applied.

Offline Automation uses the saved or live project counter configuration in its isolated bench and includes it in the setup fingerprint. Its run never advances the live counter.

Transmit-only virtual test utility: no receive-side sequence validation, CRC, E2E profile, SecOC or physical bus I/O.
