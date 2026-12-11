"""Keep the Windows helper's synchronous anonymous pipes off the Qt thread."""
from queue import Full, Queue
import subprocess
from threading import Thread

from PyQt6.QtCore import QObject, pyqtSignal

FRAME_LIMIT = 16_384


class OliverProcess(QObject):
    frame = pyqtSignal(object, bytes)
    oversize = pyqtSignal(object)
    finished = pyqtSignal(object)

    def __init__(self, program, args, parent):
        super().__init__(parent)
        self._child = subprocess.Popen([program, *args], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                       stderr=subprocess.DEVNULL, shell=False,
                                       creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        self._input = Queue(maxsize=8)
        self.stopping = False

    def start(self):
        self._writer = Thread(target=self._write, name='Oliver input', daemon=True)
        self._reader = Thread(target=self._read, name='Oliver output', daemon=True)
        self._writer.start()
        self._reader.start()

    def send(self, data):
        try:
            self._input.put_nowait(data)
        except Full:
            return False
        return True

    def _write(self):
        try:
            with self._child.stdin as stream:
                while (data := self._input.get()) is not None:
                    stream.write(data)
                    stream.flush()
        except OSError:
            if self._child.poll() is None:
                self.kill()

    def _read(self):
        try:
            with self._child.stdout as stream:
                while (line := stream.readline(FRAME_LIMIT + 2)):
                    if not line.endswith(b'\n') or len(line) > FRAME_LIMIT + 1:
                        self.oversize.emit(self)
                        break
                    self.frame.emit(self, line[:-1])
        except OSError:
            self.kill()
        finally:
            self.send(None)
            try:
                self._child.wait(timeout=2)
            except subprocess.TimeoutExpired:
                self.kill()
                self._child.wait()
            self.finished.emit(self)

    def wait(self, seconds):
        try:
            self._child.wait(timeout=seconds)
        except subprocess.TimeoutExpired:
            return False
        self._reader.join(.2)
        self._writer.join(.2)
        return True

    def kill(self):
        try:
            self._child.kill()
        except ProcessLookupError:
            return
