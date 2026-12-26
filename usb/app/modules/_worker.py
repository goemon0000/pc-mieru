"""A device worker has no reference to its page. Only the UI thread starts or joins it."""
import threading


class Worker:
    active = None  # per subclass, even across visits to the same page

    def __init__(self, session):
        self.session = session
        self.stop = threading.Event()
        self.thread = None
        self.joined = False

    @classmethod
    def occupied(cls):
        return cls.active is not None and cls.active.is_alive()

    def launch(self, task, *args):
        if self.occupied():
            return False
        self.joined = False
        self.stop.clear()
        self.thread = threading.Thread(target=task, args=args, daemon=True)
        self.thread.start()
        type(self).active = self.thread
        return True

    def close(self):
        self.stop.set()
        if self.thread is not None and not self.joined:
            self.thread.join(timeout=1.8)
            self.joined = True
