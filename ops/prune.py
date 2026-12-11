#!/usr/bin/env python3
import json
import re
import subprocess
import sys
from datetime import datetime
from pathlib import Path

BACKUP_NAME = re.compile(r"^labsoft_(\d{8})_(\d{6})\.dump\.age$")


def timestamp(name: str) -> datetime | None:
    match = BACKUP_NAME.fullmatch(Path(name).name)
    if not match:
        return None
    try:
        return datetime.strptime("".join(match.groups()), "%Y%m%d%H%M%S")
    except ValueError:
        return None


def keep_names(items: list[tuple[str, datetime]], daily: int, weekly: int, monthly: int) -> set[str]:
    keep: set[str] = set()
    ordered = sorted(items, key=lambda item: item[1], reverse=True)

    for key_func, limit in (
        (lambda value: value.date(), daily),
        (lambda value: value.isocalendar()[:2], weekly),
        (lambda value: (value.year, value.month), monthly),
    ):
        buckets: set[object] = set()
        for name, created in ordered:
            key = key_func(created)
            if key not in buckets:
                buckets.add(key)
                if len(buckets) <= limit:
                    keep.add(name)
    return keep


def local(directory: Path, keep: int) -> None:
    items = [
        (str(path), created)
        for path in directory.glob("labsoft_*.dump.age")
        if (created := timestamp(path.name)) is not None
    ]
    retained = keep_names(items, keep, 0, 0)
    removed = 0
    for name, _ in items:
        if name not in retained:
            Path(name).unlink()
            removed += 1
    print(f"Local retention kept {len(retained)} backup(s); removed {removed}.")


def remote(remote_name: str, config: str, daily: int, weekly: int, monthly: int) -> None:
    listing = subprocess.run(
        ["rclone", "--config", config, "lsjson", remote_name, "--files-only", "--recursive"],
        check=True,
        capture_output=True,
        text=True,
    )
    items = []
    for item in json.loads(listing.stdout):
        created = timestamp(item["Path"])
        if created is not None:
            items.append((item["Path"], created))

    retained = keep_names(items, daily, weekly, monthly)
    removed = 0
    for name, _ in items:
        if name not in retained:
            subprocess.run(
                ["rclone", "--config", config, "deletefile", f"{remote_name}/{name}"],
                check=True,
            )
            removed += 1
    print(f"Remote retention for {remote_name} kept {len(retained)} backup(s); removed {removed}.")


def main() -> None:
    if len(sys.argv) == 4 and sys.argv[1] == "local":
        local(Path(sys.argv[2]), int(sys.argv[3]))
        return
    if len(sys.argv) == 7 and sys.argv[1] == "remote":
        remote(sys.argv[2], sys.argv[3], int(sys.argv[4]), int(sys.argv[5]), int(sys.argv[6]))
        return
    raise SystemExit("usage: prune.py local <directory> <keep> | remote <remote> <config> <daily> <weekly> <monthly>")


if __name__ == "__main__":
    main()
