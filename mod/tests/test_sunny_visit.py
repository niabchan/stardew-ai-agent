"""Offline visitor rehearsal. No game assets, SMAPI or installed save required."""
from collections import deque
from hashlib import sha256
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET


ASSETS = Path(__file__).resolve().parents[1] / "Sunny.Companion.Mod" / "assets"
# Proposed only. Never add a Warp to either map in this rehearsal.
ARRIVAL, EXIT = (8, 6), (10, 6)
HOME_DOOR, HOME_LANDING = (5, 8), (5, 7)
YARD_DOOR, YARD_LANDING = (5, 1), (5, 2)
SUNNY_HOME, SUNNY_YARD = (5, 3), (5, 6)


def floor(name, expected_warp):
    root = ET.parse(ASSETS / f"{name}.tmx").getroot()
    if [p.get("value") for p in root.findall("./properties/property[@name='Warp']")] != [expected_warp]:
        raise ValueError("Review changed doors before reusing the visitor rehearsal")
    if (root.get("width"), root.get("height")) != ("12", "10"):
        raise ValueError("Unexpected map bounds")
    if [i.get("source") for i in root.findall("./tileset/image")] != ["CottageTiles.png"]:
        raise ValueError("Unexpected local sheet")
    layers = {}
    for layer in root.findall("layer"):
        key = layer.get("name")
        cells = list(map(int, layer.findtext("data").strip().split(",")))
        if (key in layers or len(cells) != 120 or
                (layer.get("width"), layer.get("height")) != ("12", "10") or
                any(gid < 0 or gid > 16 for gid in cells)):
            raise ValueError("Unexpected tile data")
        layers[key] = cells
    return {(i % 12, i // 12) for i in range(120)
            if layers["Back"][i] and not layers["Buildings"][i]}


def distance(tiles, start, end):
    """Count cardinal steps. Exclude other triggers and occupied tiles before calling."""
    if start not in tiles or end not in tiles:
        return None
    seen = {start}
    queue = deque([(start, 0)])
    while queue:
        (x, y), steps = queue.popleft()
        if (x, y) == end:
            return steps
        for point in ((x-1, y), (x+1, y), (x, y-1), (x, y+1)):
            if point in tiles and point not in seen:
                seen.add(point)
                queue.append((point, steps + 1))
    return None


class SunnyVisit(unittest.TestCase):
    def setUp(self):
        self.home = floor("Home", "5 8 Niabchan_SunnyYard 5 2")
        self.yard = floor("Yard", "5 1 Niabchan_SunnyHome 5 7")

    def test_reviewed_artwork(self):
        # Bind the documented frame audit to exact bytes, including image payloads.
        reviewed = {
            "Sunny.png": "0d53e65b39ff41f91aec3a7c676e54663f4a4e3bce0ca097e2cba1169b8be76b",
            "Portrait.png": "24a6e7a9ef4883bf265913aedb5d1699e944056ffed63144982d7b9c5e92f0da",
            "CottageTiles.png": "5f6e357ad14ba01ca2c13c17bb0f6c68f68a6cbc78b6adf90f8578291310d74a",
        }
        for name, digest in reviewed.items():
            self.assertEqual(sha256((ASSETS / name).read_bytes()).hexdigest(), digest, name)

    def test_visit_before_departure(self):
        # Stand one tile below Sunny, then leave without walking through the actor.
        visit = (5, 4)
        self.assertEqual(distance(self.yard - {EXIT}, ARRIVAL, YARD_DOOR), 8)
        self.assertEqual(distance(self.home - {SUNNY_HOME, HOME_DOOR}, HOME_LANDING, visit), 3)
        self.assertEqual(distance(self.home - {SUNNY_HOME}, visit, HOME_DOOR), 4)
        self.assertEqual(distance(self.yard - {YARD_DOOR}, YARD_LANDING, EXIT), 9)

    def test_yard_occupied(self):
        free = self.yard - {SUNNY_YARD}
        self.assertIsNotNone(distance(free - {EXIT}, ARRIVAL, YARD_DOOR))
        self.assertIsNotNone(distance(free - {YARD_DOOR}, YARD_LANDING, EXIT))
        self.assertEqual(distance(free - {YARD_DOOR}, ARRIVAL, EXIT), 2)

    def test_sunny_route_does_not_require_exit(self):
        free = self.yard - {EXIT, ARRIVAL}
        self.assertEqual(distance(free - {YARD_DOOR}, YARD_LANDING, SUNNY_YARD), 4)
        self.assertEqual(distance(free, SUNNY_YARD, YARD_DOOR), 5)

    def test_blocked_return(self):
        self.assertIsNone(distance(self.yard - {EXIT}, YARD_LANDING, EXIT))
        self.assertIsNone(distance(self.yard - {(5, 2), (4, 1), (6, 1)}, ARRIVAL, YARD_DOOR))
        self.assertIsNone(distance(self.home - {HOME_LANDING}, (5, 4), HOME_DOOR))


if __name__ == "__main__":
    unittest.main()
