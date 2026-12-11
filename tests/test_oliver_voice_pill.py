"""The voice protocol keeps a conversation in the compact Daisy pill."""
import json
import unittest

from PyQt6.QtTest import QTest

import test_hover


class OliverVoicePillTests(unittest.TestCase):
    window = test_hover.HoverTests.window

    def test_voice_turns_keep_one_small_pill_and_defer_a_notification(self):
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True})
        bridge = w.oliver_bridge
        session = 'b' * 32

        def frame(kind, identity=session):
            bridge._receive(json.dumps(dict(v=1, type=kind, session=identity, action='', text='')))
            QTest.qWait(1)

        frame('ready', '')
        original_size = (w.island_w, w.island_h)
        for kind, label in (('voice_listening', 'listening'), ('voice_thinking', 'thinking'),
                            ('voice_speaking', 'speaking'), ('voice_listening', 'listening')):
            frame(kind)
            self.assertEqual(w.current_state, 'Voice')
            self.assertEqual((w.island_w, w.island_h), original_size)
            self.assertTrue(w.header_widget.isVisible())
            self.assertTrue(w.daisy_eyes.isVisible())
            self.assertEqual(w.oliver_pill.accessibleName(), 'Oliver ' + label)
            self.assertTrue(w.oliver_pill.isVisible())
            self.assertFalse(w.oliver_panel.isVisible())
        w.show_notification('Calendar', 'Starts soon', 'Meet at noon')
        self.assertEqual(w.current_state, 'Voice')
        frame('voice_ended')
        self.assertFalse(w.oliver_pill.isVisible())
        self.assertEqual(w.current_state, 'Notify')

    def test_voice_does_not_replace_the_open_stage(self):
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True})
        w.change_state('Hover')
        before = w.get_island_rect()
        w._update_oliver('voice_listening', '', '')
        self.assertEqual(w.current_state, 'Hover')
        self.assertEqual(w.get_island_rect(), before)
        self.assertTrue(w.dashboard.isVisible())
        self.assertTrue(w.stage_bar.isVisible())
        self.assertEqual(w.oliver_button.accessibleName(), 'Oliver listening')
        w._update_oliver('ready', '', '')
        self.assertEqual(w.get_island_rect(), before)
        self.assertEqual(w.oliver_button.accessibleName(), 'Open Oliver')

    def test_checking_and_live_levels_drive_bars_without_touching_watchdog(self):
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True})
        bridge = w.oliver_bridge

        def send(kind, text='', session=''):
            bridge._receive(json.dumps(dict(v=1, type=kind, session=session, action='', text=text)))
            QTest.qWait(1)

        send('ready')
        self.assertFalse(bridge._deadline.isActive())
        send('voice_checking')
        self.assertEqual(w.current_state, 'Voice')
        self.assertEqual(w.oliver_pill.accessibleName(), 'Oliver hearing speech')
        self.assertTrue(w.oliver_pill.isVisible())
        self.assertFalse(bridge.active)
        self.assertFalse(bridge._deadline.isActive())
        self.assertEqual(bridge._session, '')

        send('voice_levels', '0,0,0,0,0,0,0')
        quiet_bars = w.oliver_pill.bar_lengths()
        send('voice_levels', '1,4,8,9,7,3,1')
        loud_bars = w.oliver_pill.bar_lengths()
        self.assertGreater(loud_bars[3], quiet_bars[3] + 5.0)
        self.assertFalse(bridge._deadline.isActive())
        self.assertFalse(w.oliver_pill._timer.isActive())

        # Malformed or session-bound levels are ignored.
        send('voice_levels', '9,9,9', '')
        self.assertEqual(w.oliver_pill.bar_lengths(), loud_bars)

        # Confirmed wake transitions cleanly to full-scale listening and starts watchdog.
        session = 'c' * 32
        send('voice_listening', '', session)
        self.assertEqual(w.oliver_pill.accessibleName(), 'Oliver listening')
        self.assertTrue(bridge._deadline.isActive())
        confirmed_bars = w.oliver_pill.bar_lengths()
        self.assertGreater(confirmed_bars[3], loud_bars[3])

        # voice_levels during active listening must NOT reset/extend the watchdog.
        before_remaining = bridge._deadline.remainingTime()
        QTest.qWait(40)
        send('voice_levels', '2,5,9,9,5,2,1')
        self.assertLessEqual(bridge._deadline.remainingTime(), before_remaining)

        send('voice_ended', '', session)
        self.assertEqual(w.current_state, 'Idle')
        self.assertFalse(w.oliver_pill.isVisible())

    def test_checking_surfaces_hidden_browser_and_updates_expanded_panel_and_respects_game(self):
        # Hidden/browser mode surfaces and returns cleanly.
        w = self.window({'motion_mode': 'reduced', 'oliver_enabled': True})
        w.browser_mode = True
        w.change_state('Hidden')
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='ready', session='', action='', text='')))
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_checking', session='', action='', text='')))
        QTest.qWait(1)
        self.assertEqual(w.current_state, 'Voice')
        self.assertTrue(w.oliver_pill.isVisible())
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_checking_end', session='', action='', text='')))
        QTest.qWait(1)
        self.assertEqual(w.current_state, 'Hidden')

        # Already-expanded Oliver panel updates title and live meter visibly.
        w.browser_mode = False
        w.change_state('Hover')
        w.select_feature('oliver')
        self.assertTrue(w.oliver_panel.isVisible())
        session = 'd' * 32
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_listening', session=session, action='', text='')))
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_levels', session='', action='', text='0,3,7,9,6,2,0')))
        QTest.qWait(1)
        self.assertEqual(w.oliver_panel.title.text(), 'Listening…')
        self.assertTrue(w.oliver_panel.activity_pill.isVisible())
        self.assertGreater(w.oliver_panel.activity_pill.bar_lengths()[3], 12.0)
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_ended', session=session, action='', text='')))
        QTest.qWait(1)
        self.assertFalse(w.oliver_panel.activity_pill.isVisible())

        # Game suppression blocks checking pill.
        w.change_state('Idle')
        w.game_suspended = True
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='ready', session='', action='', text='')))
        w.oliver_bridge._receive(json.dumps(dict(v=1, type='voice_checking', session='', action='', text='')))
        QTest.qWait(1)
        self.assertEqual(w.current_state, 'Idle')
        self.assertFalse(w.oliver_pill.isVisible())
