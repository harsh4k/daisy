"""Oliver’s local microphone, review, and result panel."""
from PyQt6.QtCore import Qt, pyqtSignal
from PyQt6.QtWidgets import QCheckBox, QHBoxLayout, QLabel, QPlainTextEdit, QPushButton, QVBoxLayout, QWidget
import qtawesome as qta

from oliver_bridge import IN_PROGRESS, PROMPT_ACTIONS, valid_prompt
from oliver_pill import OliverPill, VOICE_STATES
from ui_tokens import SPACING, font_css


LABELS = {
    'connecting': ('Connecting to Oliver…', 'Starting the Windows voice helper.'),
    'requesting': ('Starting microphone…', 'Speak when Daisy says it is listening.'),
    'listening': ('Listening…', 'Say one command. Oliver stops after eight seconds.'),
    'voice_checking': ('Hearing speech…', 'Checking for “Oliver”.'),
    'voice_listening': ('Listening…', 'Speak naturally. Say “stop” when done.'),
    'voice_thinking': ('Thinking…', 'Working on your request.'),
    'voice_speaking': ('Speaking…', 'Oliver is replying.'),
    'draft': ('Review command', 'Check what Oliver heard before continuing.'),
    'cancelling': ('Stopping…', ''),
    'submitting': ('Sending…', 'Oliver is submitting your confirmed request.'),
    'running': ('Working…', 'Oliver will show the result here.'),
    'result': ('Result', ''),
    'cancelled': ('Ready to try again', ''),
}
REVIEW = {
    'notepad': ('Open Notepad', 'Oliver will ask your paired Windows worker to open Notepad.'),
    'open_app': ('Open app', 'Oliver will open the app shown below on this PC.'),
    'claude_site': ('Open Claude', 'Oliver will open Claude in your default browser.'),
    'claude': ('Send to Claude', 'Check or edit the prompt before sending it to Claude.'),
    'claude_site_and_prompt': ('Open and send', 'Oliver will open Claude and send this prompt through your configured account.'),
}


class OliverPanel(QWidget):
    listen_requested = pyqtSignal()
    cancel_requested = pyqtSignal()
    confirm_requested = pyqtSignal(str)
    helper_requested = pyqtSignal()
    wake_changed = pyqtSignal(bool)

    def __init__(self):
        super().__init__(objectName='OliverPanel')
        self.setAccessibleName('Oliver voice assistant')
        self._connected = False
        self._state = 'offline'
        self._action = ''
        layout = QVBoxLayout(self)
        layout.setContentsMargins(0, 2, 0, 4)
        layout.setSpacing(SPACING['text'])
        heading = QHBoxLayout()
        heading.setSpacing(SPACING['control'])
        self.icon = QLabel()
        self.icon.setFixedSize(24, 24)
        self.title = QLabel(objectName='OliverTitle')
        self.title.setTextFormat(Qt.TextFormat.PlainText)
        self.activity_pill = OliverPill()
        self.activity_pill.hide()
        heading.addWidget(self.icon)
        heading.addWidget(self.title, 1)
        heading.addWidget(self.activity_pill)
        layout.addLayout(heading)
        self.detail = QLabel(objectName='OliverDetail')
        self.detail.setTextFormat(Qt.TextFormat.PlainText)
        self.detail.setWordWrap(True)
        layout.addWidget(self.detail)
        self.text = QPlainTextEdit(objectName='OliverText')
        self.text.setAccessibleName('Oliver transcript or result')
        self.text.setMinimumWidth(0)
        self.text.setFixedHeight(76)
        self.text.setTabChangesFocus(True)
        self.text.textChanged.connect(self._validate)
        layout.addWidget(self.text)
        layout.addStretch()
        actions = QHBoxLayout()
        actions.setSpacing(SPACING['control'])
        self.listen = self._button('Listen', self.listen_requested.emit)
        self.cancel = self._button('Cancel', self.cancel_requested.emit)
        self.confirm = self._button('Confirm', lambda: self.confirm_requested.emit(self.text.toPlainText()))
        for button in (self.listen, self.cancel, self.confirm):
            actions.addWidget(button)
        actions.addStretch()
        layout.addLayout(actions)
        setup = QHBoxLayout()
        setup.setSpacing(SPACING['control'])
        self.helper = self._button('Choose helper…', self.helper_requested.emit)
        self.wake = QCheckBox('Wake phrase')
        self.wake.setToolTip('Listen for “Oliver, wake up” while Daisy is running')
        self.wake.setAccessibleName('Listen for the Oliver wake phrase')
        self.wake.toggled.connect(self.wake_changed)
        setup.addWidget(self.helper)
        setup.addWidget(self.wake)
        setup.addStretch()
        layout.addLayout(setup)
        self.show_state('offline', '', '')

    @staticmethod
    def _button(text, slot):
        button = QPushButton(text)
        button.setMinimumHeight(32)
        button.clicked.connect(slot)
        return button

    def set_connection(self, helper, wake):
        self._connected = bool(helper)
        self.wake.blockSignals(True)
        self.wake.setChecked(wake)
        self.wake.blockSignals(False)
        self.helper.setText('Change helper…' if helper else 'Choose helper…')
        if self._state in ('offline', 'ready'):
            self.show_state(self._state, '', '')

    def show_state(self, state, text, action):
        self._state, self._action = state, action
        title, detail = LABELS.get(state, ('Oliver', ''))
        if state == 'offline':
            title = 'Oliver is offline' if self._connected else 'Connect Oliver'
            detail = text or ('Select Listen to reconnect.' if self._connected else
                              'Choose Oliver’s Start-OliverVoice.ps1 file to get started.')
        elif state == 'ready':
            title = 'Oliver is ready'
            detail = 'Say “Oliver, wake up” or select Listen.' if self.wake.isChecked() else 'Select Listen to say one command.'
        elif state == 'draft':
            button, detail = REVIEW[action]
            self.confirm.setText(button)
        elif state == 'cancelled':
            detail = text
        self.title.setText(title)
        self.detail.setText(detail)
        self.detail.setVisible(bool(detail))
        self.text.setReadOnly(state != 'draft' or action not in PROMPT_ACTIONS)
        self.text.setPlainText(text if state in ('draft', 'result') else '')
        self.text.setVisible(state in ('draft', 'result'))
        self.listen.setVisible(state not in IN_PROGRESS and state != 'connecting')
        self.listen.setEnabled(self._connected)
        self.cancel.setVisible(state in ('requesting', 'listening', 'draft') or state in VOICE_STATES)
        self.confirm.setVisible(state == 'draft')
        live_meter = state in VOICE_STATES or state == 'voice_checking'
        if live_meter:
            self.activity_pill.set_activity(state)
        else:
            self.activity_pill.set_levels(None)
        self.activity_pill.setVisible(live_meter)
        configurable = state not in IN_PROGRESS and state != 'connecting'
        self.helper.setEnabled(configurable)
        self.wake.setEnabled(configurable and self._connected)
        self._validate()

    def set_levels(self, levels):
        self.activity_pill.set_levels(levels)

    def _validate(self):
        text = self.text.toPlainText()
        valid = self._action not in PROMPT_ACTIONS or valid_prompt(text)
        self.confirm.setEnabled(self._state == 'draft' and valid)

    def set_theme(self, theme, reduced=False):
        self.activity_pill.set_style(theme, reduced)
        self.icon.setPixmap(qta.icon('ph.microphone', color=theme['text']).pixmap(22, 22))
        self.setStyleSheet(f'''
            QWidget#OliverPanel {{ background: transparent; }}
            QLabel#OliverTitle {{ {font_css('section')} color: {theme['text']}; }}
            QLabel#OliverDetail {{ {font_css('body')} color: {theme['muted']}; }}
            QPlainTextEdit#OliverText {{ {font_css('body')} color: {theme['text']};
                background: {theme['surface']}; border: 1px solid {theme['border']};
                border-radius: 8px; padding: 4px; }}
            QPushButton {{ {font_css('title')} color: {theme['text']}; background: {theme['surface']};
                border: 1px solid transparent; border-radius: 8px; padding: 0 8px; }}
            QCheckBox {{ {font_css('secondary')} color: {theme['muted']}; }}
            QPushButton:hover {{ background: {theme['hover']}; }}
            QPushButton:focus, QPlainTextEdit#OliverText:focus {{ border: 1px solid {theme['accent']}; }}
            QPushButton:disabled, QCheckBox:disabled {{ color: {theme['muted']}; }}
        ''')
