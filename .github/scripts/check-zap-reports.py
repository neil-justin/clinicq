#!/usr/bin/env python3
"""Fail when a ZAP API scan report contains a high-risk alert."""

import json
import sys
from pathlib import Path

# The OpenAPI scanner generates random identifiers and values; occasional digit runs
# match card-number patterns and raise false PII highs. Keep them in the report for
# manual review without failing the high-risk gate.
REVIEW_ONLY_HIGH_RULES = {"10062"}


def main() -> int:
    if len(sys.argv) < 2:
        print("usage: check-zap-reports.py <report.json>...", file=sys.stderr)
        return 2

    high = 0
    for name in sys.argv[1:]:
        report = json.loads(Path(name).read_text(encoding="utf-8"))
        alerts = [
            alert
            for site in report.get("site", [])
            for alert in site.get("alerts", [])
        ]
        report_high = [alert for alert in alerts if str(alert.get("riskcode")) == "3"]
        blocking_high = 0
        print(f"{name}: {len(alerts)} alert groups, {len(report_high)} high")
        for alert in report_high:
            plugin_id = str(alert.get("pluginid"))
            if plugin_id in REVIEW_ONLY_HIGH_RULES:
                print(
                    f"  REVIEW {plugin_id} {alert.get('name')} "
                    f"({alert.get('count')} instances; manual review in artifact)"
                )
                continue
            blocking_high += 1
            print(
                f"  HIGH {plugin_id} {alert.get('name')} "
                f"({alert.get('count')} instances)"
            )
        high += blocking_high
    return 1 if high else 0


if __name__ == "__main__":
    raise SystemExit(main())
