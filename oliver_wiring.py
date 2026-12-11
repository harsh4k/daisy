"""Share Daisy’s shell and saved preferences with the Oliver panel."""
from pathlib import Path

import qtawesome as qta
from PyQt6.QtCore import QTimer, QSize, Qt
from PyQt6.QtWidgets import QFileDialog

from oliver_bridge import OliverBridge
from oliver_panel import OliverPanel
from stage_bar import CrumbButton


class OliverWiringMixin:
    def create_oliver(self):
        helper = self.settings.get('oliver_helper')
        self.settings['oliver_helper'] = helper if isinstance(helper, str) else ''
        self.settings['oliver_wake'] = self.settings.get('oliver_wake') is True
        self.oliver_bridge = OliverBridge(self)
        self.oliver_panel = OliverPanel()
        self._oliver_hold = QTimer(self, singleShot=True)
        self.oliver_panel.set_connection(self.settings['oliver_helper'], self.settings['oliver_wake'])
        self.oliver_panel.listen_requested.connect(lambda: self.start_oliver(listen=True))
        self.oliver_panel.cancel_requested.connect(self.oliver_bridge.cancel)
        self.oliver_panel.confirm_requested.connect(self.oliver_bridge.confirm)
        self.oliver_panel.helper_requested.connect(self.choose_oliver_helper)
        self.oliver_panel.wake_changed.connect(self.set_oliver_wake)
        self.oliver_bridge.changed.connect(self._update_oliver)
        button = self.oliver_button = CrumbButton(objectName='StageCrumb')
        button.setText('Oliver')
        button.setFixedHeight(32)
        button.setIconSize(QSize(16, 16))
        button.setToolButtonStyle(Qt.ToolButtonStyle.ToolButtonTextBesideIcon)
        button.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        button.setAccessibleName('Open Oliver')
        button.setToolTip('Open Oliver')
        button.clicked.connect(lambda: self.select_feature('oliver'))
        self.stage_bar.power_slot.insertWidget(1, button)
        if not self.oliver_enabled():
            self.features.remove('oliver')
            button.hide()
        self.style_oliver()

    def oliver_enabled(self):
        """Oliver is off unless config.json sets oliver_enabled to true."""
        return self.settings.get('oliver_enabled') is True

    def style_oliver(self):
        self.oliver_button.setIcon(qta.icon('ph.microphone', color=self.theme['muted']))
        self.oliver_panel.set_theme(self.theme)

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
        return (self.current_state == 'Hover' and self.features[self.current_feature_index] == 'oliver'
                and (self.oliver_bridge.active or self._oliver_hold.isActive()))

    def leave_oliver(self):
        self._oliver_hold.stop()
        self.oliver_bridge.cancel()

    def _update_oliver(self, state, text, action):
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
            self.select_feature('oliver')
        elif state in ('result', 'cancelled', 'offline'):
            if self.current_state == 'Hover' and self.features[self.current_feature_index] == 'oliver':
                self.revert_timer.stop()
                self._oliver_hold.start(8000 if state == 'result' else 2500)
