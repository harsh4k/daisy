"""The compact Oliver activity indicator."""
from math import sin

from PyQt6.QtCore import QRectF, Qt, QTimer
from PyQt6.QtGui import QColor, QPainter
from PyQt6.QtWidgets import QWidget


VOICE_STATES = {'voice_listening', 'voice_thinking', 'voice_speaking'}
_ACCESSIBLE = {
    'voice_checking': 'Oliver hearing speech',
    'voice_listening': 'Oliver listening', 'voice_thinking': 'Oliver thinking',
    'voice_speaking': 'Oliver speaking',
}
_HEIGHTS = {
    'voice_checking': (4, 8, 12, 16, 12, 8, 4),
    'voice_listening': (6, 12, 20, 27, 20, 12, 6),
    'voice_thinking': (5, 5, 5, 5, 5, 5, 5),
    'voice_speaking': (10, 19, 12, 28, 15, 22, 8),
}


class OliverPill(QWidget):
    def __init__(self):
        super().__init__()
        self.setFixedSize(22, 22)
        self.setAttribute(Qt.WidgetAttribute.WA_TransparentForMouseEvents)
        self._phase = 0
        self._state = 'voice_listening'
        self._levels = None
        self._reduced = False
        self._accent = QColor()
        self._text = QColor()
        self._timer = QTimer(self, interval=40)
        self._timer.timeout.connect(self._advance)

    def set_style(self, theme, reduced):
        self._accent, self._text = QColor(theme['accent']), QColor(theme['text'])
        self._reduced = reduced
        self._sync_timer()
        self.update()

    def set_activity(self, state):
        if state not in _ACCESSIBLE:
            return
        self._state = state
        if state in ('voice_thinking', 'voice_speaking'):
            self._levels = None
        self.setAccessibleName(_ACCESSIBLE[state])
        self._phase = 0
        self.update()

    def set_levels(self, levels):
        if levels is None:
            self._levels = None
            self.update()
            return
        if len(levels) != 7:
            return
        clamped = tuple(max(0.0, min(1.0, float(v))) for v in levels)
        if self._levels is None or self._reduced:
            self._levels = clamped
        else:
            self._levels = tuple(
                old * 0.30 + new * 0.70 if new > old else old * 0.55 + new * 0.45
                for old, new in zip(self._levels, clamped)
            )
        self.update()

    def _sync_timer(self):
        if self.isVisible() and not self._reduced:
            self._timer.start()
        else:
            self._timer.stop()

    def showEvent(self, event):
        super().showEvent(event)
        self._sync_timer()

    def hideEvent(self, event):
        self._timer.stop()
        super().hideEvent(event)

    def _advance(self):
        self._phase += 0.18
        self.update()

    def bar_lengths(self):
        live = self._state in ('voice_listening', 'voice_checking') and self._levels is not None
        lengths = []
        for index, height in enumerate(_HEIGHTS[self._state]):
            if live:
                scale = 0.76 if self._state == 'voice_checking' else 1.0
                length = max(2.0, (2.5 + 13.5 * self._levels[index]) * scale)
            else:
                pulse = 1 if self._reduced else 0.84 + 0.16 * sin(self._phase + index * 0.7)
                length = max(2.0, height * .56 * pulse)
            lengths.append(length)
        return lengths

    def paintEvent(self, event):
        paint = QPainter(self)
        paint.setRenderHint(QPainter.RenderHint.Antialiasing)
        paint.setPen(Qt.PenStyle.NoPen)
        middle = self.height() / 2
        center = self.width() / 2
        for index, length in enumerate(self.bar_lengths()):
            color = QColor(self._text if self._state == 'voice_speaking' else self._accent)
            if self._state == 'voice_checking':
                color.setAlphaF(0.58)
            elif self._state == 'voice_thinking':
                color.setAlphaF(0.42 if self._reduced else 0.42 + 0.32 * sin(self._phase - index * 0.7))
            paint.setBrush(color)
            x = center - 10 + index * 3
            paint.drawRoundedRect(QRectF(x, middle - length / 2, 2, length), 1, 1)
