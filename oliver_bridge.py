"""Own one explicitly selected Oliver helper and its bounded, private stdio."""
import json
import re
from pathlib import Path
import os

from PyQt6.QtCore import QObject, Qt, QTimer, pyqtSignal, pyqtSlot

from oliver_process import FRAME_LIMIT, OliverProcess
from oliver_pill import VOICE_STATES

SESSION = re.compile(r'[0-9a-f]{32}\Z')
LEVELS = re.compile(r'[0-9](?:,[0-9]){6}\Z')
ACTIONS = {'notepad', 'open_app', 'claude_site', 'claude', 'claude_site_and_prompt'}
IN_PROGRESS = {'requesting', 'listening', 'draft', 'cancelling', 'submitting', 'running'} | VOICE_STATES
PROMPT_ACTIONS = {'claude', 'claude_site_and_prompt'}


def valid_prompt(text):
    return (bool(text.strip()) and len(text.encode('utf-16-le', 'surrogatepass')) // 2 <= 3000
            and all((char >= ' ' and not 0xD800 <= ord(char) <= 0xDFFF)
                    or char in '\t\r\n' for char in text))


class OliverBridge(QObject):
    changed = pyqtSignal(str, str, str)
    levels_changed = pyqtSignal(tuple)
    checking_changed = pyqtSignal(bool)

    def __init__(self, parent=None):
        super().__init__(parent)
        self._process = None
        self._profile = None
        self._next = None
        self._session = ''
        self._last_session = ''
        self._action = ''
        self._ready = False
        self._want_listen = False
        self._discard = False
        self._checking = False
        self.state = 'offline'
        self._deadline = QTimer(self, singleShot=True)
        self._deadline.timeout.connect(self._timeout)
        self._check_timer = QTimer(self, singleShot=True)
        self._check_timer.timeout.connect(self._clear_checking)

    def _clear_checking(self, reset_levels=True):
        self._check_timer.stop()
        was = self._checking
        self._checking = False
        if reset_levels:
            self.levels_changed.emit((0.0,) * 7)
        if was:
            self.checking_changed.emit(False)

    @property
    def active(self):
        return self.state in IN_PROGRESS

    def _show(self, state, text='', action=''):
        self.state = state
        self.changed.emit(state, text, action)

    @staticmethod
    def _command(helper, wake):
        path = Path(helper)
        if not path.is_absolute() or path.name.casefold() != 'start-olivervoice.ps1':
            raise ValueError('Choose Oliver’s Start-OliverVoice.ps1 file.')
        path = path.resolve(strict=True)
        if not path.is_file() or path.name.casefold() != 'start-olivervoice.ps1':
            raise ValueError('Choose Oliver’s Start-OliverVoice.ps1 file.')
        system = Path(os.environ.get('SystemRoot', r'C:\Windows'))
        shell = system / 'System32' / 'WindowsPowerShell' / 'v1.0' / 'powershell.exe'
        args = ['-NoProfile', '-NonInteractive', '-File', str(path), '-DaisyBridge', '-Conversation']
        if wake:
            args.append('-Wake')
        return str(shell), args

    def start(self, helper, wake=False, listen=False):
        profile = (helper, wake)
        if self._process is not None:
            if self._profile == profile and not self._process.stopping:
                if listen and not self.active:
                    if self._ready:
                        self._listen()
                    else:
                        self._want_listen = True
                return
            self._next = (helper, wake, listen)
            self._stop_process()
            return
        try:
            program, args = self._command(helper, wake)
        except (OSError, RuntimeError, ValueError):
            self._show('offline', 'Choose Oliver’s Start-OliverVoice.ps1 file to connect.')
            return
        try:
            proc = self._process = OliverProcess(program, args, self)
        except OSError:
            self._show('offline', 'Could not start the Windows voice helper. Reconnect to try again.')
            return
        self._profile = profile
        self._session = self._last_session = self._action = ''
        self._ready = self._discard = False
        self._want_listen = listen
        queued = Qt.ConnectionType.QueuedConnection
        proc.frame.connect(self._read, queued)
        proc.oversize.connect(self._invalid_frame, queued)
        proc.finished.connect(self._finished, queued)
        self._show('connecting')
        self._deadline.start(20_000)
        proc.start()

    def _send(self, kind, **fields):
        if self._process is not None:
            frame = json.dumps({'v': 1, 'type': kind, **fields}, ensure_ascii=False, separators=(',', ':'))
            data = frame.encode('utf-8') + b'\n'
            if len(data) <= FRAME_LIMIT + 1:
                return self._process.send(data)
        return False

    def _listen(self):
        if self._send('listen'):
            self._discard = False
            self._show('requesting')
            self._deadline.start(15_000)

    def confirm(self, text):
        if self.state != 'draft':
            return
        fields = {'session': self._session}
        if self._action in PROMPT_ACTIONS:
            if not valid_prompt(text):
                return
            fields['text'] = text.strip()
        if self._send('confirm', **fields):
            self._show('submitting', action=self._action)
            self._deadline.start(75_000)

    def cancel(self):
        self._clear_checking()
        if self.state == 'connecting' and self._want_listen:
            self._want_listen = False
            if not self._profile[1]:
                self.stop()
        elif self.state == 'requesting':
            self._discard = True
            self._show('cancelling')
            self._deadline.start(6_000)
        elif self.state in ('listening', 'draft') or self.state in VOICE_STATES:
            self._discard = True
            if self._send('cancel', session=self._session):
                self._show('cancelling')
                self._deadline.start(6_000)

    @pyqtSlot(object, bytes)
    def _read(self, proc, line):
        if proc is self._process and not proc.stopping:
            self._receive(line)

    @pyqtSlot(object)
    def _invalid_frame(self, proc):
        if proc is self._process and not proc.stopping:
            self._show('offline', 'Oliver returned an invalid message. Reconnect to try again.')
            self._stop_process()

    def _receive(self, line):
        try:
            event = json.loads(line)
        except (ValueError, UnicodeError, RecursionError):
            return
        if not isinstance(event, dict) or type(event.get('v')) is not int or event['v'] != 1:
            return
        kind, session, text, action = (event.get(key) for key in ('type', 'session', 'text', 'action'))
        if not all(isinstance(field, str) for field in (kind, session, text, action)):
            return
        if kind == 'voice_levels':
            if not session and (self.state in VOICE_STATES or self._checking) and LEVELS.fullmatch(text):
                self.levels_changed.emit(tuple(int(band) / 9.0 for band in text.split(',')))
            return
        if kind == 'voice_checking':
            if not session and self._ready and not self.active and not self._discard:
                was = self._checking
                self._checking = True
                self._check_timer.start(3_000)
                if not was:
                    self.checking_changed.emit(True)
            return
        if kind == 'voice_checking_end':
            if not session:
                self._clear_checking()
            return
        if kind == 'error':
            self._clear_checking()
            self._show('offline', text)
            self._stop_process()
        elif kind == 'ready' and not session and not self.active:
            self._clear_checking()
            self._ready = True
            self._deadline.stop()
            if self._want_listen:
                self._want_listen = False
                self._listen()
            elif self.state == 'connecting':
                self._show('ready')
        elif kind in VOICE_STATES:
            if (kind == 'voice_listening' and self._ready and SESSION.fullmatch(session)
                    and session != self._last_session):
                self._ready = False
                self._session = self._last_session = session
            if not session or session != self._session:
                return
            self._clear_checking(reset_levels=(kind != 'voice_listening'))
            if self._discard:
                self._send('cancel', session=session)
            else:
                self._show(kind)
                self._deadline.start(13_000 if kind == 'voice_listening' else 80_000)
        elif kind == 'listening' and self._ready and SESSION.fullmatch(session) and session != self._last_session:
            self._clear_checking()
            self._ready = False
            self._session = self._last_session = session
            if self._discard:
                self._send('cancel', session=session)
            else:
                self._show('listening')
                self._deadline.start(13_000)
        elif session and session == self._session:
            if kind == 'voice_ended':
                self._clear_checking()
                self._deadline.stop()
                self._session = ''
                self._discard = False
                self._show('ready' if not text else 'offline', text)
            elif kind == 'draft' and self._discard:
                self._send('cancel', session=session)
            elif kind == 'draft' and self.state == 'listening' and action in ACTIONS:
                self._action = action
                self._show('draft', text, action)
                self._deadline.start(65_000)
            elif kind == 'running' and self.state == 'submitting':
                self._show('running', action=self._action)
            elif kind in ('result', 'cancelled') and self.active:
                self._deadline.stop()
                self._session = ''
                self._discard = False
                self._show(kind, text)

    def _timeout(self):
        if self.state in ('submitting', 'running'):
            self._show('offline', 'Oliver lost the result. Check recent activity before retrying.')
        else:
            self._show('offline', 'Oliver stopped responding. Reconnect to try again.')
        self._stop_process()

    @pyqtSlot(object)
    def _finished(self, proc):
        if proc is not self._process:
            return
        self._process = None
        self._deadline.stop()
        proc.deleteLater()
        if self._next is not None:
            next_profile, self._next = self._next, None
            self.start(*next_profile)
        elif self.state != 'offline':
            self._show('offline', 'Oliver disconnected. Reconnect to try again.')

    def _stop_process(self):
        self._clear_checking()
        self._deadline.stop()
        proc = self._process
        if proc is not None and not proc.stopping:
            proc.stopping = True
            self._send('shutdown')
            proc.send(None)
            QTimer.singleShot(850, lambda: proc.kill() if self._process is proc else None)

    def stop(self):
        self._next = None
        self._show('offline')
        self._stop_process()

    def close(self):
        proc = self._process
        if proc is None:
            return
        self.stop()
        if not proc.wait(.7):
            proc.kill()
            proc.wait(.7)
        self._finished(proc)
