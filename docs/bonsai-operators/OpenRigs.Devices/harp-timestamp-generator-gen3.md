# Harp Timestamp Generator Gen3

The Harp Timestamp Generator Gen3 (`who_am_i = 1158`) is a hardware clock synchroniser for Harp networks. It broadcasts a shared hardware timestamp over audio jack cables, allowing all devices on the rig to record data against a common timebase rather than relying on the PC system clock.

---

## Python schema

`HarpTimestampGeneratorGen3` is defined in `open_rigs.devices` with the following fields:


| Field | Type | Default | Description |
|-------|------|---------|-------------|
| `port_name` | `str` | - | Serial port the device is connected to (e.g. `COM3`) |
| `synchronize_clock` | `bool` | `True` | Set the generator's clock to the host's UTC time on connecting, before the register dump. The generator is the clock source for the other boards, so turning this off leaves the rig on the generator's power-on time. |
| `timer_frequency` | `TimerFrequency` | `Timer1000Hz` | Rate at which timestamp events are sent to Bonsai |

`TimerFrequency` is used to set the rate at which clock events are generated on the Harp device: `Disabled`, `Timer50Hz`, `Timer100Hz`, `Timer200Hz`, `Timer500Hz`, `Timer1000Hz`. These are exposed in Bonsai by a subject that can then be used as the timestamps for the rest of your workflow. 

### Configuration example

In your `rig.py`:

```python
from open_rigs.devices import HarpTimestampGeneratorGen3, TimerFrequency

class Rig(...):
    ...
    timestamp_generator: HarpTimestampGeneratorGen3 = HarpTimestampGeneratorGen3(
        port_name="COM3",
        timer_frequency=TimerFrequency.Timer1000Hz,
    )
```

Or as YAML:

```yaml
timestamp_generator:
  port_name: COM3
  timer_frequency: Timer1000Hz
```

---

## Bonsai workflow

:::workflow
![TimestampGeneratorGen3](~/assets/workflows/devices/TimestampGeneratorGen3.svg){data-bonsai="~/src/OpenRigs.Devices/TimestampGeneratorGen3.bonsai"}
:::

The workflow has three logical sections.

### 1. Initialization sequence

On startup, when `SynchronizeClock` is true (the default), the workflow sets the generator's clock to the host's UTC time (`SynchronizeTimestamp`), waits for that to complete (`Take(1)`), then sends a write command to configure the timer frequency after a 100 ms delay, and finally writes `OperationControl` to request the register dump with the heartbeat enabled. `Concat` sequences these three messages so the timer is only configured after synchronization and we do not risk concurrent write messages clashing at the same time. `Concat` feeds the `Device` node directly and starts only when the `Device` node subscribes to it, which happens once the serial port is open. The writes therefore reach the generator in order, however long the port takes to open. After the startup writes, `Concat` passes on the commands subject described below. Depending on how hardware is configured, timestamps before 100ms may be incorrect or at an incorrect frequency. When `SynchronizeClock` is false the clock write is skipped and the timer frequency and `OperationControl` writes are sent on their own.

When `SynchronizeClock` is true the workflow also checks that the clock write took effect. At the first heartbeat after the generator's reply to the clock write it compares the generator's time with the host's UTC time, using the same 1904 epoch that `SynchronizeTimestamp` writes in. If they differ by more than 2 seconds, for example because the write was not applied and the generator is still on its power-on time, the workflow stops with an error that names the device and its port, gives both times and says that clock synchronisation failed. If that heartbeat has not arrived within 5 seconds of the first message from the generator, for example because the write was lost or the generator sends no heartbeats, the workflow stops with an error that names the device and its port and says that no heartbeat was received, so the clock could not be verified. The time taken to open the port does not count towards the 5 seconds. There is no retry. When `SynchronizeClock` is false the check does not run.

### 2. Device, commands and event bus

The `Device` node opens the serial connection to the Timestamp Generator. Its input is a `BehaviorSubject` of `HarpMessage` named `TimestampGeneratorCommands` (overridable via `CommandsSubjectName`), so any part of the workflow can send a command to the device with a `MulticastSubject` of that name. The subject reaches the `Device` node through the `Concat` of the initialization sequence, so commands are sent after the startup writes. If several commands are sent before the startup writes complete, only the latest is kept. The device emits all incoming Harp messages as an output stream, published to a named `PublishSubject` (`ClockSynchronizerEvents` by default, overridable via `EventsSubjectName`) once the reply to the `OperationControl` write has arrived. When `SynchronizeClock` is true and the write succeeds, nothing on the subject, including the register dump, carries a timestamp from before the clock was set. If the write fails, the clock check stops the workflow. A subscription to this subject allows access to these events elsewhere in the workflow.

Three properties are externalized so they can be set from the rig configuration YAML: `PortName`, `SynchronizeClock` and `TimerFrequency`. The names of the commands and events subjects can also be overridden. The register dump and the heartbeat are always on, because the `Heartbeats` subject and the clock check depend on the heartbeat.

### 3. Timestamps group

The `Timestamps` nested workflow subscribes to the same events subject and derives two outputs:

:::workflow
![TimestampGeneratorGen3 Timestamps](~/workflows/TimestampGeneratorGen3_Timestamps.bonsai)
:::

- **`Heartbeats` subject** - the raw once-per-second `TimestampSeconds` event stream, useful for monitoring clock health and sychronization across devices.
- **`Timebase` subject** - the running time since the workflow was started. The `Timer` register is parsed on every event; the first value is captured with `Take(1)` and held as the reference point. `WithLatestFrom` pairs each subsequent timer value with that reference, and `Subtract` computes the elapsed time since start. 

---

## Using the timebase in other modules

To stamp data from a non-Harp device with the hardware clock, subscribe to the `Timestamp` subject from the `Timestamps` group, pair it with your data stream using `WithLatestFrom`, then pass the result to `CreateTimestamped`:

> **Note:** Unlike native Harp devices, this timestamp is assigned in software when the event arrives on the PC, not in hardware at the moment of acquisition. It is therefore subject to PC scheduling jitter and USB latency. For applications requiring sub-millisecond timing accuracy, use a Harp device directly.

:::workflow
![UsingTimebase](~/workflows/UsingTimebase.bonsai)
:::
