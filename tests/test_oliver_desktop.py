"""Review and microphone visibility through the island's normal entry point."""
import json
import sys
import unittest
from unittest.mock import patch

from PyQt6.QtCore import QPoint
from PyQt6.QtTest import QTest

import test_hover


SAID = 'How do I make this clearer?'
HELPER = '''
import json, sys
sys.stdin.reconfigure(encoding='utf-8')
sys.stdout.reconfigure(encoding='utf-8')

session = '7' * 32
def emit(type, text='', action='', session=''):
    print(json.dumps(dict(v=1, type=type, text=text, action=action, session=session)), flush=True)

emit('ready')
for raw in sys.stdin:
    command = json.loads(raw)
    kind = command['type']
    if kind == 'shutdown':
        break
    if kind == 'listen':
        emit('listening', session=session)
        emit('draft', 'Wrong request', 'notepad', '8' * 32)
        emit('draft', 'How do I make this clearer?', 'claude', session)
    if kind == 'confirm':
        emit('running', action='claude', session=session)
        emit('result', command['text'], session=session)
        emit('ready')
    if kind == 'cancel':
        emit('cancelled', 'Request discarded.', session=session)
        emit('ready')
'''


class OliverDesktopTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def until(self, condition):
        for _ in range(400):
            if condition():
                return
            QTest.qWait(10)
        self.fail('Oliver did not reach the expected state')

    def test_oliver_is_off_by_default(self):
        w = self.window({'oliver_helper': 'fixture', 'oliver_wake': True})
        with patch.object(w.oliver_bridge, 'start') as start:
            w.start_oliver()
            w.start_oliver(listen=True)
        start.assert_not_called()
        self.assertNotIn('oliver', w.features)
        self.assertTrue(w.oliver_button.isHidden())

    def start_fixture(self):
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True, 'oliver_helper': 'fixture'})
        bridge = w.oliver_bridge
        self.addCleanup(bridge.close)
        states = []
        bridge.changed.connect(lambda state, *_: states.append(state))
        self.assertFalse(w.settings['oliver_wake'])
        self.assertEqual(bridge.state, 'offline')
        with patch.object(bridge, '_command', return_value=(sys.executable, ['-u', '-c', HELPER])):
            w.start_oliver(listen=True)
        self.until(lambda: bridge.state == 'draft')
        self.assertIn('listening', states)
        self.assertEqual(w.current_state, 'Hover')
        self.assertEqual(w.features[w.current_feature_index], 'oliver')
        self.assertTrue(w.oliver_panel.isVisible())
        return w, states

    def test_edits_and_confirms_matching_session_once(self):
        w, states = self.start_fixture()
        panel = w.oliver_panel
        self.assertEqual(panel.text.toPlainText(), SAID)
        self.assertFalse(panel.text.isReadOnly())
        self.assertFalse('running' in states)
        panel.text.setPlainText('   ')
        self.assertFalse(panel.confirm.isEnabled())
        panel.text.setPlainText('안녕하세요. Explain this result.')
        panel.confirm.click()
        panel.confirm.click()
        self.until(lambda: w.oliver_bridge.state == 'result')
        self.assertEqual(states.count('running'), 1)
        self.assertEqual(panel.text.toPlainText(), '안녕하세요. Explain this result.')
        self.assertTrue(panel.text.isReadOnly())

    def test_notify_and_pointer_leave_preserve_review_until_cancelled(self):
        w, states = self.start_fixture()
        with patch.object(test_hover.main.QCursor, 'pos', return_value=QPoint(-5000, -5000)):
            w.check_mouse_position()
        self.assertFalse(w.revert_timer.isActive())
        w.show_notification('Calendar', 'Reminder', 'Starts soon')
        self.assertEqual(w.current_state, 'Hover')
        self.assertIsNotNone(w._pending_notification)
        w.oliver_panel.cancel.click()
        self.until(lambda: w.oliver_bridge.state == 'cancelled')
        self.assertNotIn('running', states)
        w._oliver_hold.stop()
        if test_hover.APP.focusWidget():
            test_hover.APP.focusWidget().clearFocus()
        w.change_state('Idle')
        self.until(lambda: w.current_state == 'Notify')

    def test_worker_exit_shows_reconnect(self):
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True, 'oliver_helper': 'fixture'})
        w.oliver_button.click()
        with patch.object(w.oliver_bridge, '_command', return_value=(sys.executable, ['-c', 'pass'])):
            w.oliver_panel.listen.click()
        self.until(lambda: w.oliver_bridge.state == 'offline')
        self.assertEqual(w.oliver_panel.title.text(), 'Oliver is offline')
        self.assertTrue(w.oliver_panel.listen.isEnabled())

    def test_manual_panel_does_not_launch_helper_without_consent(self):
        w = self.window({'oliver_enabled': True, 'motion_mode': 'reduced'})
        w.change_state('Hover')
        w.oliver_button.click()
        w.start_oliver()
        self.assertTrue(w.oliver_panel.isVisible())
        self.assertFalse(w.oliver_panel.listen.isEnabled())
        self.assertIsNone(w.oliver_bridge._process)
        self.assertFalse(w.oliver_panel.wake.isChecked())
