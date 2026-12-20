"""Source boundaries supplement the pure C# encounter tests."""
import json
from pathlib import Path
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1] / "Sunny.Companion.FirstMeeting"


class FirstMeetingSource(unittest.TestCase):
    def test_no_deployment_or_normal_mod_reference(self):
        self.assertFalse((ROOT / "manifest.json").exists())
        project, = ROOT.glob("*.csproj")
        template = json.loads((ROOT / "manifest.template.json").read_text(encoding="utf8"))
        self.assertEqual(template["EntryDll"], project.stem + ".dll")
        xml = ET.parse(project)
        refs = [node.get("Include") for node in xml.iter("ProjectReference")]
        self.assertEqual(refs, ["../Sunny.Companion.Core/Sunny.Companion.Core.csproj"])
        self.assertEqual([node.get("Include") for node in xml.iter("Compile")], ["ModEntry.cs"])
        for path in xml.find(".//None").get("Include").split(";"):
            self.assertTrue((ROOT / path).is_file())

    def test_inert_entry_and_symmetric_subscriptions(self):
        code = (ROOT / "ModEntry.cs").read_text(encoding="utf8")
        self.assertLess(code.index("if (!session.Begin(null, Evidence()))"), code.index(" += "))
        self.assertIn("TrialEvidence? Evidence() => null", code)
        def handlers(op):
            return sorted(line.split(".Events.")[1].replace(op, " ")
                          for line in code.splitlines() if ".Events." in line and op in line)
        self.assertEqual(len(handlers(" += ")), 7)
        self.assertEqual(handlers(" += "), handlers(" -= "))
        for token in ("addCharacter(", "characters.Add(", "warpFarmer(", "AssetRequested", "WriteSaveData"):
            self.assertNotIn(token, code)
