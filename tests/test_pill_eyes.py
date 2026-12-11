import unittest
import settle
import test_hover


class PillEyesTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def test_eyes_show_in_the_pill_with_or_without_music(self):
        w = self.window({'motion_mode': 'reduced'})
        for state in ('Idle', 'Playing', 'Paused', 'Idle'):
            w.update_media(state, 'Song' if state != 'Idle' else '', 'Artist', '')
            w.update_content()
            self.assertFalse(w.daisy_eyes.isHidden(), state)
        self.assertTrue(w.focus_timer_label.isHidden(), 'the timer readout stays hidden when inactive')

    def test_legacy_icon_preferences_cannot_restore_idle_decorations(self):
        from settings_window import SettingsDialog

        for style in ('Clock', 'Aurora', 'Orbit', 'Daisy', 'Custom GIF'):
            with self.subTest(style=style):
                w = self.window({'idle_icon': style, 'custom_idle_icon': 'missing.gif'})
                self.assertIsNone(w.header_widget.findChild(type(w.album_art_thumb), 'IconLabel'))
                self.assertIsNone(w.header_widget.findChild(type(w.album_art_thumb), 'TitleLabel'))
                self.assertFalse(w.daisy_eyes.isHidden())
                self.assertTrue(w.album_art_thumb.isHidden())
                self.assertTrue(w.now_playing.isHidden())
        dialog = SettingsDialog({'idle_icon': 'Daisy'}, lambda _: (True, ''))
        self.addCleanup(dialog.close)
        self.assertNotIn('idle_icon', dialog.controls)
        self.assertNotIn('custom_idle_icon', dialog.controls)
        self.assertEqual(type(dialog.preview.eyes), type(w.daisy_eyes))

    def test_eyes_are_centred_between_the_leading_and_trailing_slots(self):
        w = self.window({'motion_mode': 'reduced'})
        w.update_media('Idle', '', '', '')
        w.update_content()
        test_hover.APP.processEvents()
        centre = w.daisy_eyes.mapTo(w.header_widget, w.daisy_eyes.rect().center()).x()
        self.assertAlmostEqual(centre, w.header_widget.width() / 2, delta=3)


if __name__ == '__main__':
    unittest.main()
