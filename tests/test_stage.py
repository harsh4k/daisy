import unittest
from PyQt6.QtCore import QPoint, QPointF
from PyQt6.QtGui import QColor
from PyQt6.QtWidgets import QToolButton
import settle
import stage_wash
import test_hover

APP = test_hover.APP


class StageTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def open_now(self, config=None):
        w = self.window(dict({'motion_mode': 'reduced'}, **(config or {})))
        w.change_state('Hover')
        w.select_feature('dashboard')
        self.assertTrue(settle.settle_shell(w))
        APP.processEvents()
        return w

    def test_no_icon_dock_remains(self):
        w = self.open_now()
        self.assertFalse([b for b in w.findChildren(QToolButton) if b.objectName() == 'NavButton'])
        self.assertTrue(w.dashboard.isVisible())
        self.assertTrue(w.dashboard.glance_column.isVisible())

    def test_crumb_reads_now_at_home_and_leads_back_from_any_page(self):
        w = self.open_now()
        crumb = w.stage_bar.crumb
        self.assertEqual(crumb.text(), 'Now')
        self.assertTrue(crumb.property('home'))
        for feature in ('weather', 'calendar', 'month', 'tools'):
            w.select_feature(feature)
            self.assertTrue(settle.settle_shell(w))
            self.assertFalse(crumb.property('home'), feature)
            self.assertEqual(crumb.toolTip(), 'Back to Now')
            crumb.click()
            self.assertTrue(settle.settle_shell(w))
            self.assertEqual(w.features[w.current_feature_index], 'dashboard')

    def test_each_shortcut_opens_its_page_or_tab(self):
        w = self.open_now()
        targets = {'files': ('tools', w.tools_panel.shelf),
                   'approvals': ('tools', w.approvals_panel),
                   'system': ('tools', w.system_card), 'modes': ('tools', w.modes_panel),
                   'month': ('month', None), 'weather': ('weather', None)}
        self.assertEqual(set(w.dashboard.glances), set(targets))
        for key, (feature, widget) in targets.items():
            w.select_feature('dashboard')
            self.assertTrue(settle.settle_shell(w))
            w.dashboard.glances[key].click()
            self.assertTrue(settle.settle_shell(w))
            self.assertEqual(w.features[w.current_feature_index], feature)
            if widget is not None:
                self.assertIs(w.tools_panel.tabs.currentWidget(), widget)

    def test_now_uses_one_short_label_per_shortcut(self):
        w = self.open_now()
        self.assertEqual([button.text() for button in w.dashboard.glances.values()],
                         ['File Shelf', 'Approvals', 'System', 'Modes', 'Calendar', 'Weather'])

    def test_every_page_is_flat_black_without_a_gradient_wash(self):
        w = self.open_now()
        rect = w.get_island_rect()
        point = QPointF(rect.x() + rect.width() * .2, rect.y() + rect.height() * .45)
        def sample():
            image = w.grab().toImage()
            ratio = image.devicePixelRatio()
            return image.pixelColor(round(point.x() * ratio), round(point.y() * ratio))
        colours = {}
        for feature in ('dashboard', 'weather', 'month', 'tools'):
            w.select_feature(feature)
            self.assertTrue(settle.settle_shell(w))
            self.assertEqual(w._wash_page, feature)
            self.assertEqual(w._wash_mix, 1., 'reduced motion switches the light at once')
            self.assertEqual(stage_wash.spots(w, feature), ())
            colours[feature] = sample().name()
        self.assertEqual(set(colours.values()), {'#000000'}, colours)
        if APP.focusWidget():
            APP.focusWidget().clearFocus()  # focus inside the island keeps it open on purpose
        w.change_state('Idle')
        self.assertTrue(settle.settle_shell(w))
        self.assertEqual(w.current_state, 'Idle')
        self.assertIsNone(w._wash_page, 'the pill carries no page light')

    def test_now_page_follows_the_album_colour(self):
        w = self.open_now()
        w.update_media('Playing', 'Midnight City', 'M83', '#1db954')
        self.assertEqual(w.dashboard.eyebrow.text(), 'NOW PLAYING')
        w.update_media('Paused', 'Midnight City', 'M83', '#1db954')
        self.assertEqual(w.dashboard.eyebrow.text(), 'PAUSED')

    def test_system_usage_moved_to_tools(self):
        w = self.open_now()
        tabs = w.tools_panel.tabs
        labels = [tabs.tabText(i) for i in range(tabs.count())]
        self.assertIn('System', labels)
        w.update_perf({'cpu': 12, 'ram': 48, 'disk': 70, 'down': 0, 'up': 0})
        self.assertEqual(w.system_card.metric_values['ram'].text(), '48%')
        self.assertFalse(hasattr(w.dashboard, 'metric_values'), 'Now no longer shows RAM')


    def test_focus_ring_shows_for_keyboard_only(self):
        from PyQt6.QtCore import Qt
        w = self.open_now()
        crumb, glance = w.stage_bar.crumb, w.dashboard.glances['weather']
        w.activateWindow()
        glance.setFocus(Qt.FocusReason.MouseFocusReason)
        APP.processEvents()
        self.assertFalse(glance.property('keyboard'), 'a click leaves no ring')
        glance.clearFocus()
        glance.setFocus(Qt.FocusReason.TabFocusReason)
        APP.processEvents()
        self.assertTrue(glance.property('keyboard'), 'Tab shows the ring')
        crumb.setFocus(Qt.FocusReason.ActiveWindowFocusReason)
        APP.processEvents()
        self.assertFalse(crumb.property('keyboard'), 'window activation leaves no ring')
        self.assertFalse(glance.property('keyboard'))
        self.assertEqual(w.dashboard.play.focusPolicy(), Qt.FocusPolicy.TabFocus)


if __name__ == '__main__':
    unittest.main()
