"""Regression checks for the wake-only recovery path."""

from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "services" / "speech"))
from verify_wake import match_addressed


class WakeAddressChecks(unittest.TestCase):
    def test_keyword_can_recover_a_misheard_bare_wake(self):
        for phrase in ("Wake up.", "All over, wake up!", "Ollie, are you there?"):
            with self.subTest(phrase=phrase):
                self.assertIsNone(match_addressed(phrase))
                self.assertEqual("wake", match_addressed(phrase, keyword=True))

    def test_keyword_cannot_authorize_an_inferred_command(self):
        for phrase in ("Olivia, wake up.", "I told Oliver to open Calculator.",
                       "All over, open Calculator.", ""):
            with self.subTest(phrase=phrase):
                self.assertIsNone(match_addressed(phrase, keyword=True))

    def test_exact_address_keeps_inline_commands(self):
        self.assertEqual("wake", match_addressed("Oliver, wake, up."))
        self.assertTrue(match_addressed("Oliver, open Calculator.").startswith("address "))

    def test_recent_session_can_recover_a_wake_without_executing_a_task(self):
        for phrase in ("Wake up.", "All of her, wake up."):
            self.assertIsNone(match_addressed(phrase))
            self.assertEqual("wake", match_addressed(phrase, recently_listening=True))
        for phrase in ("Olivia, wake up.", "I said wake up.", "Wake up and open Calculator."):
            self.assertIsNone(match_addressed(phrase, recently_listening=True))


if __name__ == "__main__":
    unittest.main()
