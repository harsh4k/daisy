"""Keyboard-accessible shortcuts for the expanded island."""
import qtawesome as qta
from PyQt6.QtCore import QSize, Qt
from PyQt6.QtWidgets import QPushButton, QSizePolicy

from focus_ring import KeyboardFocusRing
from ui_tokens import font_css


class GlanceButton(KeyboardFocusRing, QPushButton):
    def __init__(self, key, label, icon_name, parent=None):
        super().__init__(label, parent)
        self.key, self.icon_name = key, icon_name
        self.setObjectName('Glance')
        self.setAccessibleName(label)
        self.setToolTip(label)
        self.setCursor(Qt.CursorShape.PointingHandCursor)
        self.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Fixed)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        self.setFixedHeight(43)
        self.setIconSize(QSize(17, 17))

    def set_theme(self, theme):
        self.setIcon(qta.icon(self.icon_name, color=theme['accent' if self.key == 'oliver' else 'muted']))
        self.setStyleSheet(f'''
            QPushButton#Glance {{ background: {theme['surface']}; border: 1px solid transparent;
                border-radius: 12px; text-align: left; padding: 0 10px;
                min-height: 41px; max-height: 41px;
                color: {theme['text']}; {font_css('title')} }}
            QPushButton#Glance:hover {{ background: {theme['hover']}; }}
            QPushButton#Glance:pressed {{ border-color: {theme['muted']}; }}
            QPushButton#Glance[keyboard="true"] {{ border-color: {theme['accent']}; }}
        ''')
