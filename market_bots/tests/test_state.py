import copy
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from importlib.util import find_spec

from market_bots.fleet import Config

IPO = dict(id=7, symbol='DEMO', totalShares=37, pricePerShare=10, openedAt='2026-01-01T00:00:00Z')


class StateTests(unittest.TestCase):
    def test_quota_is_one_frozen_plan_for_all_workers(self):
        self.assertIsNotNone(find_spec('market_bots.store'), 'durable plan missing')
        from market_bots.store import quota
        cfg = Config.example()
        with TemporaryDirectory() as d:
            first = {w['id']: quota(Path(d), cfg, w, IPO) for w in cfg.workers.values()}
            self.assertEqual(first[90001], 7)
            self.assertEqual(sum(first.values()) - 7, 11)
            self.assertEqual(sorted(v for k, v in first.items() if k != 90001), [2, 3, 3, 3])
            new = copy.deepcopy(cfg.raw)
            new.update(maker_percent=100, regular_percent=0)
            new['workers'][0]['strategy'] = 'trend'
            new['workers'].append(dict(name='new', id=18, email='n@example.invalid', strategy='maker'))
            cfg = Config(new)
            for w in reversed(cfg.workers.values()):
                self.assertEqual(quota(Path(d), cfg, w, IPO), first.get(w['id'], 0))
            with self.assertRaises(ValueError):
                quota(Path(d), cfg, w, IPO | {'totalShares': 3700})

    def test_simultaneous_different_rosters_never_publish_a_mixed_plan(self):
        from concurrent.futures import ThreadPoolExecutor
        from threading import Barrier
        from market_bots.store import quota
        old = Config.example()
        new = Config(old.raw | {'maker_percent': 0, 'regular_percent': 100})
        with TemporaryDirectory() as d:
            barrier = Barrier(8)
            def request(i):
                cfg = old if i % 2 else new
                barrier.wait()
                return quota(Path(d), cfg, cfg.workers['maker-a'], IPO)
            with ThreadPoolExecutor(8) as pool:
                results = list(pool.map(request, range(8)))
            self.assertIn(results, [[0] * 8, [7] * 8])
            self.assertEqual(len(list(Path(d).iterdir())), 1)

    def test_private_state_is_exclusive_and_identity_bound(self):
        from market_bots.store import Journal
        bot = Config.example().workers['maker-a']
        with TemporaryDirectory() as d:
            with Journal(Path(d), bot) as j:
                j.save(pending={'id': 42})
                with self.assertRaises(BlockingIOError), Journal(Path(d), bot):
                    pass
            with Journal(Path(d), bot) as j:
                self.assertEqual(j.data['pending'], {'id': 42})
            with self.assertRaises(ValueError), Journal(Path(d), bot | {'email':'other@example.invalid'}):
                pass
