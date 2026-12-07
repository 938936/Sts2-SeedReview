#!/usr/bin/env python3
"""Inspect a SeedReview review log directory.

Usage:
    python inspect_review_log.py <review-log-dir>

Reads review-start.json and floors.jsonl (when present) and prints the plan's
card sequences plus the original history's combat card-choice groups. This makes
it easy to compare "base cards" with relic-added cards without opening huge
JSON files by hand.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path


CATEGORY = {
    "monster": "Monster",
    "elite": "Elite",
    "boss": "Boss",
    "shop": "Shop",
}


def category_of(point: dict) -> str | None:
    point_type = point.get("map_point_type")
    rooms = point.get("rooms") or [{}]
    room_type = rooms[-1].get("room_type")
    if point_type in CATEGORY:
        return CATEGORY[point_type]
    return CATEGORY.get(room_type)


def print_plan(root: dict) -> None:
    plan = root.get("plan") or {}
    print("== plan ==")
    print(f"mode={plan.get('Mode')} seed={plan.get('Seed')} character={plan.get('Character')}")
    print(f"ascension={plan.get('Ascension')} acts={plan.get('Acts')}")

    for sequence in plan.get("CardSequences") or []:
        print(f"\n-- CardSequence {sequence.get('Key')} next={sequence.get('Next')} --")
        for index, entry in enumerate(sequence.get("Entries") or []):
            cards = [c.get("Id") for c in entry.get("Cards") or []]
            added = [c.get("Id") for c in entry.get("AddedCards") or []]
            print(f"  [{index}] base={len(cards)} {cards}")
            if added:
                print(f"        added={len(added)} {added}")


def print_history(root: dict) -> None:
    history = root.get("history") or {}
    points = history.get("map_point_history") or []
    if not points:
        return

    print("\n== history combat card choices ==")
    floor = 0
    for act, act_points in enumerate(points, 1):
        for point in act_points:
            floor += 1
            category = category_of(point)
            if category not in ("Monster", "Elite", "Boss"):
                continue
            stats = (point.get("player_stats") or [{}])[0]
            choices = stats.get("card_choices") or []
            if not choices:
                continue
            picked = [c["card"]["id"] for c in choices if c.get("was_picked")]
            print(
                f"act{act} floor{floor} {category:6s} choices={len(choices)} "
                f"picked={picked}"
            )
            for i, choice in enumerate(choices):
                print(f"    {i} picked={choice.get('was_picked')} {choice['card']['id']}")


def print_floors(root_dir: Path) -> None:
    path = root_dir / "floors.jsonl"
    if not path.exists():
        return
    print("\n== floors ==")
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        row = json.loads(line)
        relics = row.get("relics") or []
        print(
            f"act{row.get('act')} floor{row.get('floor')} "
            f"{row.get('map_point')}/{row.get('room')} model={row.get('model')} "
            f"relics={relics}"
        )


def main() -> int:
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    root_dir = Path(sys.argv[1])
    start = root_dir / "review-start.json"
    if not start.exists():
        print(f"missing {start}", file=sys.stderr)
        return 1

    root = json.loads(start.read_text(encoding="utf-8"))
    print_plan(root)
    print_history(root)
    print_floors(root_dir)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
