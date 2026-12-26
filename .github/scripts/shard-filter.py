#!/usr/bin/env python3
"""Emit a VSTest filter for one deterministic shard of test classes from stdin."""

import os
import re
import sys
import zlib

ENTRY = re.compile(r"^[A-Za-z0-9_.]+\.[A-Za-z0-9_]+$")


def main() -> int:
    shard = int(os.environ["SHARD"])
    shards = int(os.environ["SHARDS"])
    classes = {
        line.strip().rsplit(".", 1)[0]
        for line in sys.stdin
        if line.startswith(("    ", "\t")) and ENTRY.match(line.strip())
    }
    selected = [name for name in sorted(classes) if zlib.crc32(name.encode()) % shards == shard]
    print("|".join(f"FullyQualifiedName~{name}" for name in selected))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
