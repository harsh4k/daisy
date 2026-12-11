import unittest

import test_hover


class NotificationInboxRemovalTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def test_saved_inbox_setting_cannot_restore_the_tab_or_shortcut(self):
        from dashboard_panel import GLANCES
        window = self.window({'motion_mode': 'reduced', 'notification_inbox_enabled': True})
        tabs = window.tools_panel.tabs
        self.assertNotIn('Inbox', [tabs.tabText(i) for i in range(tabs.count())])
        self.assertNotIn('Inbox', [item[1] for item in GLANCES])
        self.assertIsNotNone(window.oliver_bridge)

