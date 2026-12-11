"""The edge line, the pill and the open island must read as one continuous motion."""
import unittest
from unittest.mock import Mock, patch
from PyQt6.QtCore import QPoint
from PyQt6.QtTest import QTest
import test_hover
import settle


class HoverOpenMotionTests(unittest.TestCase):
    def go(self, w, state):
        if test_hover.APP.focusWidget():
            test_hover.APP.focusWidget().clearFocus()  # focus inside the island keeps it open on purpose
        w.change_state(state)

    def window(self):
        helper = test_hover.HoverTests()
        # 'auto' follows Windows, and a CI runner has animations off: motion must be explicit.
        window = helper.window({'motion_mode': 'full'})
        self.addCleanup(helper.doCleanups)
        return window

    def frames(self, w, duration_ms):
        """Sample (width, height, top edge) on every geometry update."""
        samples = []
        original = w.set_island_size

        def logged(width, height):
            original(width, height)
            samples.append((w.island_w, w.island_h, w.get_island_rect().top()))
        w.set_island_size = logged
        self.addCleanup(lambda: setattr(w, 'set_island_size', original) if 'set_island_size' in w.__dict__ else None)
        QTest.qWait(duration_ms)
        return samples

    def to_edge_line(self, w):
        self.go(w, 'Hidden')
        self.assertTrue(settle.settle_shell(w))
        self.assertEqual((w.island_w, w.island_h), (96, 4))
        self.assertEqual(w.get_island_rect().top(), 0)

    def test_island_top_edge_never_snaps_when_opening_is_interrupted(self):
        for hold_ms in (0, 30, 90, 160):
            w = self.window()
            self.to_edge_line(w)
            self.go(w, 'Idle')
            QTest.qWait(hold_ms)
            self.go(w, 'Hover')
            samples = self.frames(w, 900)
            self.assertTrue(settle.settle_shell(w))
            ys = [y for _, _, y in samples] + [w.get_island_rect().top()]
            for a, b in zip(ys, ys[1:]):
                self.assertGreaterEqual(b, a - 0.01, ('top edge moved up', hold_ms, ys))
                self.assertLessEqual(b - a, 4.0, ('top edge snapped', hold_ms, ys))
            self.assertEqual(w.get_island_rect().top(), 10)

    def test_interrupted_opening_never_shrinks_or_vanishes(self):
        for hold_ms in (0, 30, 90):
            w = self.window()
            self.to_edge_line(w)
            self.go(w, 'Idle')
            QTest.qWait(hold_ms)
            start = (w.island_w, w.island_h)
            self.go(w, 'Hover')
            samples = self.frames(w, 260)
            self.assertTrue(samples)
            self.assertGreaterEqual(min(h for _, h, _ in samples), min(start[1], 4) - 1, ('height collapsed', hold_ms))
            # While the shell is still smaller than the pill it only grows.
            widths = [width for width, _, _ in samples if width < w.IDLE_W - 10]
            for a, b in zip(widths, widths[1:]):
                self.assertGreaterEqual(b, a - 1, ('width dipped', hold_ms, widths))
            self.assertTrue(settle.settle_shell(w))
            self.assertEqual((w.island_w, w.island_h), (624, 272))

    def test_opening_a_settled_pill_never_pinches_or_overshoots(self):
        w = self.window()
        self.go(w, 'Hover')
        self.assertTrue(settle.settle_shell(w))
        self.go(w, 'Idle')
        self.assertTrue(settle.settle_shell(w))
        self.assertEqual((w.island_w, w.island_h), (w.IDLE_W, w.IDLE_H))
        self.go(w, 'Hover')
        samples = [(w.IDLE_W, w.IDLE_H, w.get_island_rect().top())] + self.frames(w, 250)
        self.assertTrue(samples)
        widths = [width for width, _, _ in samples]
        self.assertEqual(widths, sorted(widths))
        self.assertEqual(widths[-1], 624)


    def test_motion_snapshot_is_transparent_so_no_grey_panel_flashes(self):
        w = self.window()
        self.go(w, 'Hover')
        self.assertTrue(settle.settle_shell(w))
        layer = w.content_layer
        layer.capture()
        self.addCleanup(layer.release)
        image = layer.pixmap.toImage()
        # QWidget.grab() filled this with the opaque window colour (grey in dark mode).
        for point in ((2, 2), (image.width() // 2, image.height() - 3), (image.width() - 3, 2)):
            self.assertEqual(image.pixelColor(*point).alpha(), 0, point)
        painted = [image.pixelColor(x, y).alpha() for x in range(0, image.width(), 9) for y in range(0, image.height(), 9)]
        self.assertGreater(max(painted), 200, 'the content itself is still in the picture')

    def test_rehover_during_close_does_not_squeeze_the_expanded_panel(self):
        w = self.window()
        self.go(w, 'Hover')
        w.anim_group.setCurrentTime(w.anim_group.duration())
        self.go(w, 'Idle')
        w.anim_group.setCurrentTime(100)
        before = (w.island_w, w.island_h)
        self.assertGreater(before[0], w.IDLE_W)
        with patch.object(test_hover.main.QCursor, 'pos',
                          return_value=w.mapToGlobal(w.get_island_rect().center().toPoint())):
            w.check_mouse_position()
        self.assertEqual(w.current_state, 'Hover')
        w.anim_group.setCurrentTime(45)
        self.assertGreaterEqual(w.island_w, before[0])
        self.assertGreaterEqual(w.island_h, before[1])

    def test_live_and_snapshot_content_share_a_fixed_horizontal_anchor(self):
        w = self.window()
        self.go(w, 'Hover')
        w.anim_group.setCurrentTime(w.anim_group.duration())
        layer = w.content_layer
        layer.capture()
        painter = Mock()
        anchor = (w.width() - layer.width) // 2
        for width in (621, 622, 623, 624, 625, 626, 627):
            with self.subTest(width=width):
                w.set_island_size(width, w.island_h)
                layer.paint(painter, w.get_island_rect())
                self.assertEqual(painter.drawPixmap.call_args.args[0], anchor)
                self.assertEqual(w.island_root.x() + w.content_container.x(), anchor)


    def test_closing_never_collapses_below_the_pill(self):
        for style in ('Default', 'Notch Nook'):
            w = self.window()
            w.island_style = style
            self.go(w, 'Hover')
            self.assertTrue(settle.settle_shell(w))
            self.go(w, 'Idle')
            samples = self.frames(w, 700)
            self.assertTrue(settle.settle_shell(w))
            self.assertGreaterEqual(min(h for _, h, _ in samples), w.IDLE_H - 2, (style, 'height collapsed'))
            self.assertGreaterEqual(min(width for width, _, _ in samples), w.IDLE_W - 3, (style, 'width collapsed'))
            self.assertEqual((w.island_w, w.island_h), (w.IDLE_W, w.IDLE_H))


    def test_notification_waits_while_the_island_is_open_then_shows(self):
        w = self.window()
        self.go(w, 'Hover')
        self.assertTrue(settle.settle_shell(w))
        w._pointer_over = True  # the pointer is on the island
        w.show_notification('Discord', 'Alex', 'hello')
        w.show_key_event('Caps Lock', True)
        self.assertEqual(w.current_state, 'Hover', 'the open island is not collapsed by an alert')
        self.assertEqual(w._pending_notification, ('Discord', 'Alex', 'hello'))
        w._pointer_over = False
        self.go(w, 'Idle')
        QTest.qWait(900)
        self.assertEqual(w.current_state, 'Notify')
        self.assertEqual(w.event_title, 'Discord')

    def test_pending_notification_waits_again_when_pointer_reopens_panel(self):
        w = self.window()
        self.go(w, 'Hover')
        w._pointer_over = True
        w.show_notification('Discord', 'Alex', 'hello')
        w._pointer_over = False
        self.go(w, 'Idle')
        QTest.qWait(150)
        with patch.object(test_hover.main.QCursor, 'pos',
                          return_value=w.mapToGlobal(w.get_island_rect().center().toPoint())):
            w.check_mouse_position()
        QTest.qWait(600)
        self.assertEqual(w.current_state, 'Hover')
        self.assertEqual(w._pending_notification, ('Discord', 'Alex', 'hello'))
        w._pointer_over = False
        self.go(w, 'Idle')
        QTest.qWait(600)
        self.assertEqual(w.current_state, 'Notify')
        self.assertEqual(w.event_title, 'Discord')

    def test_overlay_resizes_and_moves_in_one_step(self):
        import overlay_fit
        w = self.window()
        w.move = lambda *a, **k: self.fail('a separate move shows the island shifted for a frame')
        overlay_fit.fit(w, 700, 340)
        self.assertEqual((w.width(), w.height()), (700, 340))
        self.assertEqual(w.x(), w.get_centered_x(700))
        overlay_fit.fit(w, 400, 120)
        self.assertEqual((w.width(), w.height()), (400, 120))
        self.assertEqual(w.x(), w.get_centered_x(400))


if __name__ == '__main__':
    unittest.main()
