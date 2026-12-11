"""Share Daisy’s shell and saved preferences with the Oliver panel."""
from pathlib import Path

import qtawesome as qta
from PyQt6.QtCore import QTimer, QSize, Qt
from PyQt6.QtWidgets import QFileDialog

from oliver_bridge import OliverBridge
from oliver_panel import OliverPanel
from oliver_pill import OliverPill, VOICE_STATES
from stage_bar import CrumbButton


class OliverWiringMixin:
    def create_oliver(self):
        helper = self.settings.get('oliver_helper')
        self.settings['oliver_helper'] = helper if isinstance(helper, str) else ''
        self.settings['oliver_wake'] = self.settings.get('oliver_wake') is True
        self.oliver_bridge = OliverBridge(self)
        self.oliver_panel = OliverPanel()
        self.oliver_pill = OliverPill()
        self.oliver_pill.hide()
        self._voice_active = False
        self._voice_checking = False
        self._oliver_hold = QTimer(self, singleShot=True)
        self.oliver_panel.set_connection(self.settings['oliver_helper'], self.settings['oliver_wake'])
        self.oliver_panel.listen_requested.connect(lambda: self.start_oliver(listen=True))
        self.oliver_panel.cancel_requested.connect(self.oliver_bridge.cancel)
        self.oliver_panel.confirm_requested.connect(self.oliver_bridge.confirm)
        self.oliver_panel.helper_requested.connect(self.choose_oliver_helper)
        self.oliver_panel.wake_changed.connect(self.set_oliver_wake)
        self.oliver_bridge.changed.connect(self._update_oliver)
        self.oliver_bridge.levels_changed.connect(self._update_oliver_levels)
        self.oliver_bridge.checking_changed.connect(self._update_oliver_checking)
        button = self.oliver_button = CrumbButton(objectName='StageCrumb')
        button.setFixedHeight(32)
        button.setIconSize(QSize(16, 16))
        button.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        button.setAccessibleName('Open Oliver')
        button.setToolTip('Open Oliver')
        button.clicked.connect(lambda: self.select_feature('oliver'))
        self.stage_bar.power_slot.insertWidget(1, button)
        if not self.oliver_enabled():
            self.features.remove('oliver')
            button.hide()
            self.dashboard.remove_glance('oliver')
        self.style_oliver()

    def oliver_enabled(self):
        """Oliver is off unless config.json sets oliver_enabled to true."""
        return self.settings.get('oliver_enabled') is True

    def style_oliver(self):
        reduced = getattr(self, 'reduced_motion', False)
        self.oliver_panel.set_theme(self.theme, reduced)
        self.oliver_pill.set_style(self.theme, reduced)
        self.update_voice_indicator()

    def update_voice_indicator(self):
        showing_voice = self._voice_active or self._voice_checking
        compact = showing_voice and self.current_state in ('Idle', 'Voice')
        self.oliver_pill.setVisible(compact)
        self.now_playing.setVisible(not compact and self.media_state in ('Playing', 'Paused'))
        color = self.theme['accent' if showing_voice else 'muted']
        label = self.oliver_pill.accessibleName() if showing_voice else 'Open Oliver'
        self.oliver_button.setIcon(qta.icon('ph.microphone', color=color))
        self.oliver_button.setAccessibleName(label)
        self.oliver_button.setToolTip(label)

    def start_oliver(self, listen=False):
        helper, wake = self.settings['oliver_helper'], self.settings['oliver_wake']
        if self.oliver_enabled() and helper and (listen or wake):
            self.oliver_bridge.start(helper, wake, listen)

    def choose_oliver_helper(self):
        self.is_dialog_open = True
        try:
            selected, _ = QFileDialog.getOpenFileName(
                self, 'Choose Oliver’s voice helper', self.settings['oliver_helper'],
                'Oliver voice helper (Start-OliverVoice.ps1)')
            if selected and Path(selected).name.casefold() == 'start-olivervoice.ps1':
                previous = self.settings['oliver_helper']
                self.settings['oliver_helper'] = selected
                if self.save_settings():
                    self.oliver_bridge.stop()
                    self.oliver_panel.set_connection(selected, self.settings['oliver_wake'])
                    self.start_oliver()
                else:
                    self.settings['oliver_helper'] = previous
        finally:
            self.is_dialog_open = False
            self.rearm_notification_timer()
            self.flush_pending_notification()

    def set_oliver_wake(self, enabled):
        previous = self.settings['oliver_wake']
        self.settings['oliver_wake'] = enabled
        if not self.save_settings():
            self.settings['oliver_wake'] = previous
            self.oliver_panel.set_connection(self.settings['oliver_helper'], previous)
        elif enabled:
            self.start_oliver()
        else:
            self.oliver_bridge.stop()
            self.oliver_panel.set_connection(self.settings['oliver_helper'], False)

    def oliver_protects_panel(self):
        return (self._voice_active and self.oliver_bridge.active) or (
            self.current_state == 'Hover' and self.features[self.current_feature_index] == 'oliver'
            and (self.oliver_bridge.active or self._oliver_hold.isActive()))

    def leave_oliver(self):
        self._oliver_hold.stop()
        self.oliver_bridge.cancel()

    def _update_oliver_levels(self, levels):
        if self._voice_active or self._voice_checking:
            self.oliver_pill.set_levels(levels)
            self.oliver_panel.set_levels(levels)

    def _update_oliver_checking(self, active):
        if active:
            if (self._voice_active or self.oliver_bridge.active or self.game_suspended or
                    self.game_guard.is_active() or self.is_dialog_open or self.is_editing_tasks):
                return
            self._voice_checking = True
            self.oliver_pill.set_activity('voice_checking')
            self.oliver_panel.show_state('voice_checking', '', '')
            if self.current_state in ('Idle', 'Hidden'):
                if self.browser_mode or self.browser_guard.is_active():
                    self.browser_open = True
                self.change_state('Voice')
            self.update_voice_indicator()
            return
        if not self._voice_checking:
            return
        self._voice_checking = False
        if not self._voice_active:
            self.oliver_pill.set_levels(None)
            self.oliver_panel.show_state(self.oliver_bridge.state, '', '')
            if self.current_state == 'Voice':
                self.browser_open = False
                self.change_state('Hidden' if self.browser_mode else 'Idle')
            self.update_voice_indicator()
            if self.current_state != 'Hover':
                self.flush_pending_notification()

    def _update_oliver(self, state, text, action):
        if state in VOICE_STATES:
            self._voice_checking = False
            self._show_voice_activity(state)
            self.oliver_panel.show_state(state, text, action)
            return
        if (self._voice_active or self._voice_checking) and state in ('ready', 'offline'):
            self._voice_active = False
            self._voice_checking = False
            self.oliver_pill.set_levels(None)
            if self.current_state == 'Voice':
                self.browser_open = False
                self.change_state('Hidden' if self.browser_mode else 'Idle')
            self.update_voice_indicator()
            if self.current_state != 'Hover':
                self.flush_pending_notification()
        self.oliver_panel.show_state(state, text, action)
        if state == 'listening':
            if self.game_suspended or self.game_guard.is_active() or self.is_dialog_open or self.is_editing_tasks:
                self.oliver_bridge.cancel()
                return
            if self.browser_mode or self.browser_guard.is_active():
                self.browser_open = True
            self.revert_timer.stop()
            if self.is_charging:
                self.charging_anim.stop()
                self.is_charging = False
                self.charging_phase = 0.0
            if (self.current_state != 'Hover'
                    or self.features[self.current_feature_index] != 'oliver'):
                self.select_feature('oliver')
        elif state in ('result', 'cancelled', 'offline'):
            if self.current_state == 'Hover' and self.features[self.current_feature_index] == 'oliver':
                self.revert_timer.stop()
                self._oliver_hold.start(8000 if state == 'result' else 2500)

    def _show_voice_activity(self, state):
        if self.game_suspended or self.game_guard.is_active() or self.is_dialog_open or self.is_editing_tasks:
            self.oliver_bridge.cancel()
            return
        self.oliver_pill.set_activity(state)
        self._voice_active = True
        if self.browser_mode or self.browser_guard.is_active():
            self.browser_open = True
        self.revert_timer.stop()
        self.charging_anim.stop()
        self.is_charging = False
        self.charging_phase = 0.0
        if self.current_state not in ('Voice', 'Hover'):
            self.change_state('Voice')
        self.update_voice_indicator()
