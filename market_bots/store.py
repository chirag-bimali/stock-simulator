"""Local Docker volumes only. A single private writer; immutable fleet-wide IPO plans."""
import fcntl
import json
import os
from tempfile import NamedTemporaryFile

from .fleet import integer


def sync_directory(path):
    fd = os.open(path, os.O_RDONLY | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


def publish(path, data, *, first_only=False):
    with NamedTemporaryFile('w', dir=path.parent, delete=False) as f:
        try:
            json.dump(data, f, allow_nan=False, sort_keys=True)
            f.flush()
            os.fsync(f.fileno())
            if first_only:
                try:
                    os.link(f.name, path)  # Readers never see a partially written plan.
                except FileExistsError:
                    pass
            else:
                os.replace(f.name, path)
            sync_directory(path.parent)
        finally:
            if os.path.exists(f.name):
                os.unlink(f.name)


class Journal:
    def __init__(self, directory, bot):
        self.path = directory / 'journal.json'
        self.identity = [bot['id'], bot['email']]

    def __enter__(self):
        self.lock = (self.path.parent / '.lock').open('a')
        try:
            fcntl.flock(self.lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            if self.path.exists():
                self.data = json.loads(self.path.read_text())
                if self.data['identity'] != self.identity or self.data['version'] != 1:
                    raise ValueError('state belongs to a different investor or version')
            else:
                self.data = {}
                self.save(identity=self.identity, version=1, managed=[], pending=None,
                          funding=None, deposits_done=0, cursor=0, denied_ipos=[])
            return self
        except BaseException:
            self.lock.close()
            raise

    def save(self, **fields):
        updated = self.data | fields
        publish(self.path, updated)
        self.data = updated

    def __exit__(self, *exc):
        self.lock.close()


def quota(directory, config, bot, ipo):
    ipo_id = integer(ipo['id'], 1, 2147483647)
    supply = integer(ipo['totalShares'], 1, 2**63 - 1)
    identity = [ipo_id, ipo['symbol'], ipo['openedAt'], supply, str(ipo['pricePerShare'])]
    path = directory / f'ipo-{ipo_id}.json'
    if not path.exists():
        seats = {}
        for group, percent in config.percent.items():
            members = sorted((w for w in config.workers.values() if w['ipo_shares'] and
                              (w['strategy'] == 'maker') == (group == 'maker')), key=lambda w: w['id'])
            if members:
                each, extra = divmod(supply * percent // 100, len(members))
                for i, member in enumerate(members):
                    # Rotate who receives the indivisible shares between IPOs.
                    n = each + ((i - ipo_id) % len(members) < extra)
                    seats[str(member['id'])] = min(n, member['ipo_shares'], member['max_position'])
        publish(path, {'ipo': identity, 'seats': seats}, first_only=True)
    plan = json.loads(path.read_text())
    if plan['ipo'] != identity:
        raise ValueError('IPO identity changed; refusing to replace frozen plan')
    return integer(plan['seats'].get(str(bot['id']), 0), 0, supply)
