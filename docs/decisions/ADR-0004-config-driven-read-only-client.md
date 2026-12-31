# ADR-0004: Config-Driven Multi-Endpoint Read-Only Console Client

- Status: Accepted (phase 0)
- Date: 2026-12-31
- Supersedes (for `Scada.ConsoleClient` only): single-point CLI/output contract in `docs/plans/phase-0-architecture.md`

## Context

The original phase-0 `Scada.ConsoleClient` accepted a single point through `--host`, `--port`, `--type`, `--ca`,
`--ioa` and used the mapper `Iec104ClientAdapter`. With the RTU Simulator now supporting many signals, the client
must display all valid Digital/Analog changes from one or more endpoints in a single client process. The prior
`asdu_rejected reason=decode_failed type_id=36 cot=SPONTANEOUS ca=1` message was a mapping/filter rejection (the old
client expected Digital/TypeID 30 at CA 1/IOA 1001 and rejected TypeID 36), not a structural decode failure.

## Decision

1. **Runtime config files are separated.**
   - `config/simulator.config.json` is read only by the simulator (GUI/legacy CLI).
   - `config/scada-client.config.json` is read only by `Scada.ConsoleClient`.
   - Neither loader accepts the other program's document shape.

2. **Client configuration schema (version 1).**
   - Root: `schemaVersion: 1`, `endpoints[]`.
   - Endpoint: `endpointId`, `host` (IPv4), `port`, `signals[]`.
   - Signal: `signalId`, `displayName`, `expectedKind` (`digital` / `analog`), `commonAddress`,
     `informationObjectAddress`, `acceptedTypeIds`, `enabled`.
   - `signalId` is unique across the whole document; `(commonAddress, informationObjectAddress)` is unique per
     endpoint; the same CA/IOA may be used by different endpoints.
   - `acceptedTypeIds` accepts only `30` for Digital and `36` for Analog. No artificial signal-count limit exists.

3. **Signal mapping key:** `(EndpointId, CommonAddress, InformationObjectAddress)`. Received TypeID must be in the
   mapped signal's `acceptedTypeIds`. Unknown or disabled signals never mutate configuration.

4. **CLI contract change:** `--config <path>` is required. `--host`, `--port`, `--type`, `--ca`, `--ioa` are removed
   and rejected with exit code 64. Operational options remain: `--connect-timeout-ms`, `--gi-timeout-ms`,
   `--max-retries`, `--retry-base-delay-ms`, `--retry-max-delay-ms`, `--run-for-ms`, `--help`.
   Invalid/missing/corrupt config exits 64 with empty stdout.

5. **Protocol behavior:** one independent connection per endpoint; exactly one General Interrogation per endpoint
   connection (sent for the first configured signal's common address); all ASDUs and all information objects are
   decoded, including multi-object ASDUs with both `SQ=0` and `SQ=1`. Supported TypeIDs: `30 M_SP_TB_1`,
   `36 M_ME_TF_1`, `100 C_IC_NA_1`.

   - **Raw callback contract (lib60870.NET 2.3.0):** `Connection.HandleConnection` calls
     `recvRawMessageHandler(...)`; only when it returns `true` does the library run `checkMessage(...)` on the
     same frame. `checkMessage` validates the peer N(S)/N(R), increments `receiveSequenceNumber` and
     `unconfirmedReceivedIMessages`, parses the ASDU for the optional library handler, and lets the connection
     loop send an S-frame when `unconfirmedReceivedIMessages >= W` (or during STOPDT); `handleTimeouts` sends
     the S-frame on T2 and disconnects on T1 for unconfirmed sent I-frames. Therefore `Iec104EndpointClient`'s
     raw callback is strictly observation-only and always returns `true`, including on malformed frames and
     callback exceptions. The strict custom decoder (`Iec104ClientDecoder`) consumes the ASDU exactly once in
     the raw callback; no `ASDUReceivedHandler` is registered, so there is no duplicate decode/delivery.
   - **Sequence/S-frame ownership:** lib60870 owns `sendSequenceNumber`, `receiveSequenceNumber`, the
     unconfirmed-I-frame counter, W/T2 S-frame emission and T1/T2/T3 timers. The client never sends manual
     S-frames and never suppresses protocol processing.
   - **APCI parameters:** the client derives `APCIParameters` from `T3KeepAlive` as `T3=N`, `T1=2*N`,
     `T2=clamp(N-1, 1, 10)`, `T0=10`, with lib60870 defaults `K=12` and `W=8`. With the console-client
     default (`T3KeepAlive=20s`) the client uses `K=12, W=8, T0=10, T1=40, T2=10, T3=20`; the simulator uses
     `new Server()` defaults `K=12, W=8, T0=10, T1=15, T2=10, T3=20`. The server's 15s T1 is not increased;
     the connection stays alive because the client acknowledges GI I-frames by T2/W (and answers T3 test
     frames).
   - **General Interrogation policy:** phase 0 has no periodic GI and adds no GI timer. One GI is sent per
     successful `ConnectAsync` (initial connection or genuine reconnect). Each send logs `interrogation_sent`
     with `endpoint_id`, `common_address`, `qoi`, `reason`, `connection_id`, `timestamp`; the reason is
     `initial_connect` for the endpoint's first connection and `reconnect` after the first `Connected` state
     (the `Iec104EndpointClient.InterrogationReason` init property defaults to `initial_connect` for direct
     users).
   - **Optional sequence trace:** an internal `Iec104SequenceTraceEntry` sink (only accepted by an internal
     constructor used by tests/debug) records `timestamp`, `connection_id`, `direction`, `frame_type`,
     `send_sequence_number`, `receive_sequence_number`, `last_confirmed_receive_sequence_number`,
     `unconfirmed_i_frames`, `s_frame_sent`, `s_frame_reason`. Production construction passes no sink, so no
     high-volume trace is logged.

6. **Error classification events:** `decode_failed` (structural), `unmapped_signal` (unknown CA/IOA or disabled),
   `type_mismatch` (known signal, incompatible TypeID), `unsupported_type` (no decoder), 
   `protocol_negative_response` (negative flag / negative GI), `test_data_received` (Test flag; kept in a separate
   test state snapshot and never emitted as operational `SAMPLE`). Warning/error logs carry the contracted field set
   including `level`, `event_name`, `endpoint_id`, `type_id`, `cause_of_transmission`, `test_flag`,
   `negative_flag`, `common_address`, `ioa`, `signal_id`, `expected_kind`, `actual_kind`, `expected_type_ids`,
   `actual_type_id`, `reason`.

7. **Stdout contract change:**
   - `SAMPLE|endpoint_id=...|signal_id=...|display_name=...|type=...|common_address=...|information_object_address=...|value=...|quality=...|src=...Z|recv=...Z|state=...|reason=...`
   - `STATE|endpoint_id=...|state=...|attempt=...|reason=...`

## Consequences

- Existing single-point `Iec104ClientAdapter`, `AcquisitionRunner`, `Iec104AsduMapper`,
  `Iec104ConnectionOptions`, simulator schema and legacy simulator CLI surface remain intact and tested; the new
  client uses `Iec104EndpointClient` and `Iec104ClientDecoder` alongside them.
- Consumers that parsed the old client CLI flags or old SAMPLE/STATE field names must migrate to the new config
  file and field names. The legacy `ConsoleFormatter.FormatSample`/`FormatState` stay available for compatibility.
- The raw-callback contract fix resolves the ~15s disconnect/GI loop: before returning `true`, the callback
  returned `false` for I-frames, so lib60870 skipped `checkMessage`, never confirmed received I-frames, and the
  server's default 15s T1 closed the connection; `AcquisitionRunner` then reconnected and sent another GI.
- Phase 0 remains read-only with no TLS/authentication; only trusted isolated networks are suitable.
