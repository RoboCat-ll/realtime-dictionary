"""Check synthetic annotation integrity, not model accuracy or personal interest."""
import collections
import json
from pathlib import Path
import unittest


class PersonalizationCasesTest(unittest.TestCase):
    def test_annotation_boundaries_and_splits(self):
        data = json.loads(Path(__file__).with_name("personalization_cases.json").read_text(encoding="utf-8"))
        cases = data["cases"]
        self.assertEqual(80, len(cases))
        self.assertEqual(80, len({case["id"] for case in cases}))
        self.assertEqual({"design": 40, "holdout": 40}, dict(collections.Counter(c["split"] for c in cases)))
        self.assertEqual(4, len({c["group"] for c in cases}))
        for group, count in collections.Counter(c["group"] for c in cases).items():
            self.assertEqual(20, count, group)
        for case in cases:
            self.assertEqual("unlabeled", case["user_need"])
            for concept in case["concepts"]:
                self.assertEqual(concept["text"], case["text"][concept["start"]:concept["end"]])


if __name__ == "__main__":
    unittest.main()
