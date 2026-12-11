import unittest
from PyQt6.QtCore import QPoint, QRect, QRectF
from PyQt6.QtGui import QColor
import test_hover

APP = test_hover.APP


class PillDesignTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def rect_of(self, w, widget):
        return QRect(widget.mapTo(w, QPoint()), widget.size())

    def test_audio_bars_appear_only_with_media_and_follow_the_album_colour(self):
        w = self.window({'motion_mode': 'full'})
        bars = w.now_playing
        self.assertFalse(bars.isVisibleTo(w))
        w.update_media('Playing', 'Song', 'Artist', '#1db954')
        APP.processEvents()
        self.assertTrue(bars.isVisibleTo(w))
        self.assertTrue(bars.timer.isActive())
        self.assertEqual(bars.tint, QColor('#1db954'))
        self.assertEqual(w.ambient_tint(), QColor('#1db954'))
        w.update_media('Paused', 'Song', 'Artist', '#1db954')
        self.assertTrue(bars.isVisibleTo(w))
        self.assertFalse(bars.timer.isActive(), 'paused bars hold still')
        w.update_media('Idle', '', '', '#000000')
        self.assertFalse(bars.isVisibleTo(w))
        self.assertEqual(w.ambient_tint(), QColor(w.theme['accent']))

    def test_leading_and_trailing_slots_mirror_around_the_centred_eyes(self):
        for style in ('Default', 'Notch Nook'):
            w = self.window({'island_style': style})
            APP.processEvents()
            shell = w.get_island_rect()
            leading = self.rect_of(w, w.leading_spacer)
            trailing = self.rect_of(w, w.trailing_slot)
            text = self.rect_of(w, w.daisy_eyes)
            self.assertEqual(leading.size(), trailing.size())
            self.assertLessEqual(abs((leading.left() - shell.left()) - (shell.right() - trailing.right())), 1.5)
            self.assertLessEqual(abs(text.center().x() - shell.center().x()), 1.5)
            self.assertLessEqual(abs(leading.center().y() - shell.center().y()), 1.5)

    def test_notch_has_small_concave_ears_and_round_lower_corners(self):
        w = self.window({'island_style': 'Notch Nook'})
        rect = QRectF(100, 0, 180, 40)
        outline = w.notch_outline(rect).boundingRect()
        self.assertAlmostEqual(outline.width(), 180 + 2 * w.NOTCH_EAR, places=3)
        self.assertEqual(w.get_current_radius(), 12.)
        w.set_island_size(624, 272)
        self.assertEqual(w.get_current_radius(), 28.)

    def test_bars_show_live_levels_when_the_output_changes(self):
        w = self.window({'motion_mode': 'full'})
        w.update_media('Playing', 'Song', 'Artist', '#1db954')
        bars = w.now_playing
        bars.set_levels([.8, .15, .15, .15, .15, .15])
        before = bars.grab().toImage()
        bars.set_levels([.15, .15, .15, .8, .15, .15])
        self.assertNotEqual(before, bars.grab().toImage())


if __name__ == '__main__':
    unittest.main()
