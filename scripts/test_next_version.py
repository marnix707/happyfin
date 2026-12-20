#!/usr/bin/env python3
"""Tests for next-version.py (run: python3 scripts/test_next_version.py)."""
import importlib.util
import os
import unittest

spec = importlib.util.spec_from_file_location("nv", os.path.join(os.path.dirname(__file__), "next-version.py"))
nv = importlib.util.module_from_spec(spec)
spec.loader.exec_module(nv)


class NextVersion(unittest.TestCase):
    def test_first_release_is_the_base(self):
        self.assertEqual(nv.next_version("0.1.1.0", []), "0.1.1.0")

    def test_counts_up_in_the_last_number_only(self):
        self.assertEqual(nv.next_version("0.1.1.0", ["0.1.1.0"]), "0.1.1.1")
        self.assertEqual(nv.next_version("0.1.1.0", ["0.1.1.1", "0.1.1.0"]), "0.1.1.2")
        self.assertEqual(nv.next_version("0.1.1.0", ["0.1.1.9"]), "0.1.1.10")   # numeric, not text, comparison

    def test_older_lines_do_not_matter(self):
        self.assertEqual(nv.next_version("0.1.1.0", ["0.1.0.0", "0.1.0.7"]), "0.1.1.0")

    def test_raising_the_base_starts_a_new_line(self):
        self.assertEqual(nv.next_version("0.2.0.0", ["0.1.1.0", "0.1.1.5"]), "0.2.0.0")
        self.assertEqual(nv.next_version("0.2.0.0", ["0.2.0.0"]), "0.2.0.1")

    def test_forgotten_base_is_an_error_not_a_downgrade(self):
        with self.assertRaises(ValueError):
            nv.next_version("0.1.0.0", ["0.1.1.0"])

    def test_garbage_in_manifest_is_ignored_and_bad_base_rejected(self):
        self.assertEqual(nv.next_version("0.1.1.0", ["nonsense", "1.2", ""]), "0.1.1.0")
        with self.assertRaises(ValueError):
            nv.next_version("0.1", [])

    def test_the_real_repository_base_is_valid(self):
        nv.parse(nv.read_base())


if __name__ == "__main__":
    unittest.main()
