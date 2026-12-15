"""API for loading data from a open-rigs dataset.

Data files in a open-rigs dataset are named following the logging specification:

    <Device>_[<Channel>_]<SessionDateTime>[_<ChunkID>].<ext>

where `<SessionDateTime>` is the local time the session started, with its UTC offset
(`YYYY-MM-DDTHHMMSS+OOOO`), and `<ChunkID>` is an optional integer chunk index, counting from 0.

The swc-aeon `load` function expects the start time of each chunk to be encoded in the file name, so
`load` here replaces it, while reusing the swc-aeon readers to decode each file.
"""

import datetime
import re
from dataclasses import dataclass
from os import PathLike
from pathlib import Path
from typing import Literal

import pandas as pd
from swc.aeon.io.api import to_datetime
from swc.aeon.io.reader import Reader

_FILE_NAME_SUFFIX = re.compile(
    r"_(?P<session_datetime>\d{4}-\d{2}-\d{2}T\d{6}[+-]\d{4})(?:_(?P<chunk_id>0|[1-9]\d*))?$"
)


@dataclass(frozen=True, order=True)
class LogFileName:
    """The session and chunk encoded in the name of a data file."""

    session_datetime: datetime.datetime
    """The local time the session started, with its UTC offset."""

    chunk_id: int | None
    """The chunk index of the file, or `None` if the data was logged without chunking."""

    session_datetime_text: str
    """The session date time as written in the file name, e.g. `2026-12-15T161056+0000`."""


def parse_file_name(path: str | PathLike) -> LogFileName:
    """Parses the session date time and chunk index from the name of a data file.

    Args:
        path: Path to a data file named `<Device>_[<Channel>_]<SessionDateTime>[_<ChunkID>].<ext>`.

    Returns:
        The session date time and chunk index encoded in the file name.

    Raises:
        ValueError: The file name does not end with a session date time and optional chunk index.
    """
    stem = Path(path).stem
    match = _FILE_NAME_SUFFIX.search(stem)
    if match is None:
        raise ValueError(
            f"'{Path(path).name}' does not follow the naming convention "
            "<Device>_[<Channel>_]<SessionDateTime>[_<ChunkID>].<ext>."
        )
    text = match["session_datetime"]
    chunk_id = match["chunk_id"]
    return LogFileName(
        session_datetime=datetime.datetime.strptime(text, "%Y-%m-%dT%H%M%S%z"),
        chunk_id=None if chunk_id is None else int(chunk_id),
        session_datetime_text=text,
    )


def _sort_key(item: tuple[LogFileName, Path]) -> tuple[datetime.datetime, int, str]:
    name, path = item
    return name.session_datetime, -1 if name.chunk_id is None else name.chunk_id, str(path)


def _set_index(data: pd.DataFrame) -> None:
    if not isinstance(data.index, pd.DatetimeIndex):
        data.index = to_datetime(data.index)
    else:
        data.index = pd.to_datetime(data.index, utc=True)
    data.index.name = "time"


def _empty(reader: Reader) -> pd.DataFrame:
    return pd.DataFrame(columns=reader.columns, index=pd.DatetimeIndex([], name="time", tz=datetime.UTC))


def find_files(root: str | PathLike | list[str] | list[PathLike], reader: Reader) -> list[Path]:
    """Finds every data file read by a reader below the root path, in acquisition order.

    Files are ordered by session date time, and then by chunk index, so that data from several sessions
    or runs of the same session is read in the order it was logged.

    Args:
        root: The root path, or sequence of paths, where data is stored. A file found below more than
            one root, with the same name, is read only from the first root.
        reader: A data stream reader object used to read data from the dataset.

    Returns:
        The paths to the data files, in acquisition order.
    """
    roots = [root] if isinstance(root, str | PathLike) else root
    files: dict[str, tuple[LogFileName, Path]] = {}
    for path in roots:
        for file in Path(path).glob(f"**/{reader.pattern}.{reader.extension}"):
            if file.name not in files:
                files[file.name] = (parse_file_name(file), file)
    return [path for _, path in sorted(files.values(), key=_sort_key)]


def load(
    root: str | PathLike | list[str] | list[PathLike],
    reader: Reader,
    start: datetime.datetime | None = None,
    end: datetime.datetime | None = None,
    inclusive: Literal["both", "neither", "left", "right"] = "both",
    **kwargs,
) -> pd.DataFrame:
    """Loads data for a stream from the root path of a open-rigs dataset.

    Reads every data file for the stream with the specified reader, and concatenates the data in
    acquisition order (see `find_files`), indexed by time.

    Note:
        The time span of a chunk cannot be worked out from its file name, so every file for the stream
        is read, and the data is then filtered to the `start` and `end` bounds. Any timezone-naive values
        in `start` and `end` are treated as UTC.

    Args:
        root: The root path, or sequence of paths, where data is stored. This can be a session
            directory, or any parent directory to load data from several sessions.
        reader: A data stream reader object used to read data from the dataset.
        start: The left bound of the time range to extract.
        end: The right bound of the time range to extract.
        inclusive: Specifies whether the `start` and `end` bounds are inclusive or exclusive.
            Options are "both", "left", "right", or "neither".
        **kwargs: Optional keyword arguments to forward to `reader` when reading each file.

    Returns:
        A DataFrame containing the data for the stream, indexed by time.
    """
    files = find_files(root, reader)
    if len(files) == 0:
        return _empty(reader)

    data = pd.concat([reader.read(file, **kwargs) for file in files])
    _set_index(data)
    if start is None and end is None:
        return data

    if not data.index.is_monotonic_increasing:
        data = data.sort_index(kind="stable")
    keep = pd.Series(True, index=data.index)
    if start is not None:
        start = pd.to_datetime(start, utc=True)
        keep &= data.index >= start if inclusive in ("both", "left") else data.index > start
    if end is not None:
        end = pd.to_datetime(end, utc=True)
        keep &= data.index <= end if inclusive in ("both", "right") else data.index < end
    return data[keep.to_numpy()]
