# Open Rigs data logging specification

Status: draft. Source of decisions: [open-rigs/roadmap#37](https://github.com/open-rigs/roadmap/issues/37).

This document defines how a standard Open Rigs experiment lays out its data on disk.

Requirement keywords (MUST, SHOULD, MAY) are used in the RFC 2119 sense.

## 1. Directory structure

All data for one session MUST be written under a single session directory:

```
<Root>/
└── sub-<Subject>/
    └── ses-<Session>/
        ├── <Device>/
        │   ├── <Device>_[<Channel>]_<SessionDateTime>_[<ChunkID>].<extension>
        │   └── ...
        ├── <Device>/
        │   └── ...
        └── ...
```

| Segment | Meaning |
|---|---|
| `<Root>` | Rig-local data root, configured on `LogController` (`Path`). |
| `sub-<Subject>` | Subject identifier (`SubjectId`). |
| `ses-<Session>` | Session identifier (`SessionId`). |
| `<Device>` | One directory per logged device or data stream. The name is the logger's `Name` property, up to the first underscore. |
| `<Channel>`              | Optional part of the filename. When included this is an integer specifying the channel or register of a device stream from a multi-channel device. | 
| `<SessionDateTime>` | The unified session time (i.e. when the session was started). `DateTime` format is modified ISO 8601 with `:` removed in the time portion. Local time with 4-digit UTC offset: `YYYY-MM-DDTHHMMSS+OOOO` |
| `<ChunkID>`              | Optional part of the filename. When included this is a counter that increments with each chunked portion of data. It is intended to allow monotonic ordering of individual data chunks from a device. | 
| `<extension>`              | File type of the data, e.g. `.bin` or `.csv`.| 

The session directory is the unit of a dataset. Everything needed to interpret the data MUST live inside it (see sections 5 and 6).

## 2. File naming

Files are named by device and the optional ID of the chunk they contain:

```
<Device>_<SessionDateTime>_[<ChunkID>].<extension>
```

Multi-channel devices, where a single device produces several independent streams (for example one Harp register per file), insert the channel between device and time:

```
<Device>_[<Channel>]_<SessionDateTime>_[<ChunkID>].<extension>
```

Rules:

- `<Channel>` MUST only be present for genuinely multi-channel devices. Single-stream devices MUST NOT emit a placeholder channel such as `0`.
- `<ChunkID>` MUST be the start of the chunk index the file covers (section 3), and increase monotonically with each new chunk to allow proper ordering.
- `<ChunkID>` does not use leading zeros. The indices start at `0` and digit positions increase with chunks (e.g. `0`, `1` ... `10`, `11` ... `100`, `101`).

Examples:

```
sub-Algernon/ses-ABC_2F/Behavior/Behavior_2026-09-10T130000+0000.bin
sub-Algernon/ses-ABC_2F/Behavior/Behavior_32_2026-09-10T130000+0000.bin
sub-Algernon/ses-ABC_2F/Camera0/Camera0_2026-09-10T130000+0000_0.csv
sub-Algernon/ses-ABC_2F/Camera0/Camera0_2026-09-10T130000+0000_1.csv
```

### Session IDs

`<Session>` is intentionally left undefined here. Its purpose is to allow datasets to be organised and / or grouped flexibly according to an individual user's requirements. Some examples:

- Internal lab ID method that includes an ID for rig and experimenter: `NGR2_AE` to allow quick dataset searching by either of these parameters.
- An experiment is run over 2 rigs, e.g. ephys PC and stimulus PC, and we want to link the datasets logged by each PC. Each workflow run can use the same session ID to identify the separate folders as part of the same experiment.

## 3. Chunking (GroupByTime)

Loggers MAY optionally split their outputs into chunks using `GroupByTime` The default chunk size is one hour. A new file is opened for each chunk and named with an integer ID (section 2). Chunk boundaries are defined based one the chunk size and the timestamp of data passed through the logger. E.g. if chunk size is set to 1 hour, chunk start times will be aligned to the beginning of each hour, with the hour mark being determined from the data timestamp (rather than the session `DateTime`, for example).

Rationale: a single file per device per session does not scale to video or electrophysiology. The cost of working with split files is paid once, in the Open Rigs analysis API.

Loggers MAY expose `ChunkSize` so that a rig can choose a different whole-hour chunk size. 

Where loggers do not use chunking, the resulting data stream is saved into a single file without `<ChunkID>`.

## 4. Timestamps

Every logged record MUST carry a timestamp column named `Seconds`, in seconds on the rig's reference clock. For rigs using Harp this is the Harp clock. For tabular formats it MUST be the first column. For Harp binary files the timestamp is part of the message encoding.

## 5. Device metadata (YAML)

For every multi-channel device (section 2), Harp or otherwise, the logger MUST save the device schema as a YAML file in the device directory, named `<Device>/<Device>.yml`. The schema MUST describe every channel that appears in the `<Channel>` position of that device's file names. For Harp devices this is the device's `device.yml`, which gives the register map needed to decode files of the form `<Device>_<Register>_<SessionDateTime>_[<ChunkID>].bin` files.

## 6. Session settings (JSON)

Every complete dataset MUST include the settings the workflow ran with, saved as JSON inside the session directory. Settings files are written once per session and are not chunked.

For a standard OpenRigs experiment there are usually three settings files, one per configuration passed to the workflow at start:

| Settings | Content |
|---|---|
| ExperimentSession | Who and what was run: subject, session, experimenter, notes. |
| Rig | Hardware configuration of the rig: devices, ports, calibrations. |
| TaskLogic | Parameters of the task or protocol. |

These settings files SHOULD be saved in the same format as described above, and generally will not require chunking. The `<Device>` should also be named after the settings type, e.g.:

```
sub-Algernon/ses-ABC_2F/TaskLogic/TaskLogic_2026-09-10T130000+0000.json
```

Each settings file SHOULD be self-describing enough that a reader can tell which of the three it is.

## 7. Data collection principles

1. **Know which timestamps are real.** Save everything with a timestamp, but the dataset MUST make it possible to tell a hardware timestamp (for example a Harp message timestamp) from a software timestamp (for example one attached by `WithLatestFrom`). Do not mix the two in one column without recording which is which.
2. **Random numbers must be recoverable.** If a randomly drawn value cannot be recovered exactly from the logged data (for example a reward duration that is only approximately recoverable from hardware timings), the drawn value MUST be logged explicitly, for example as a software event. Alternatively use a deterministic random source and log its seed. The seed approach is only valid if the order of draws does not depend on the subject's behaviour.
3. **Sync pulses must be unambiguous.** When synchronising devices on different clocks with a shared pulse, the pulse pattern MUST contain enough randomness that alignment can be recovered even if data are missing or shifted by a frame.
4. **Settings files should be sufficient to repeat a session**. A settings file should represent the complete set of parameters required to re-run a session with the same conditions. Where randomness or conditional events occur in a session, these should be also logged such that a particular run of a session can in theory be repeated / simulated.
