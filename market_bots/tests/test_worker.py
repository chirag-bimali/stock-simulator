"""Exercise complete ticks and process restarts with a private investor API fixture."""
import copy
from datetime import datetime, timedelta, timezone
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from market_bots.fleet import Config
from market_bots.store import Journal
from test_policy import holdings, order


def stamp(seconds=0):
    return (datetime.now(timezone.utc) + timedelta(seconds=seconds)).isoformat()


class Simulator:
    def __init__(self):
        self.wallet = {'balance': 0, 'deposits': []}
        self.orders, self.ipos, self.posts, self.keys, self.stocks = [], [], [], {}, []
        self.holdings = holdings(0)
        self.history = [dict(price=10, recordedAt=stamp())]
        self.book = dict(stockId=8, currentPrice=10, buys=[], sells=[])
        self.drop = False
        self.before_post = lambda: None

    def verify(self):
        pass

    def get(self, path):
        return copy.deepcopy({'investor/wallet':self.wallet, 'investor/portfolio':self.holdings,
                              'investor/orders/open':self.orders, 'investor/ipos':self.ipos,
                              'market/stocks':self.stocks, 'market/stocks/8/history':self.history,
                              'market/stocks/8/orderbook':self.book}[path])

    def post(self, path, body, guard):
        self.before_post()
        guard()
        self.posts.append((path, body.copy()))
        if path == 'investor/wallet/deposit':
            assert body['method'] == 'BankTransfer'
            key = body['idempotencyKey']
            if key not in self.keys:
                self.wallet['balance'] += body['amount']
                d = dict(id=len(self.keys)+1, status='Completed', method=body['method'],
                         amount=body['amount'], referenceId='fixture-' + str(len(self.keys)))
                self.keys[key] = d
                self.wallet['deposits'].insert(0, d)
            result = self.keys[key]
        elif path == 'investor/ipos/apply':
            ipo = next(i for i in self.ipos if i['id'] == body['ipoId'])
            assert not ipo['mySharesRequested']
            ipo['mySharesRequested'] = body['sharesRequested']
            self.wallet['balance'] -= ipo['pricePerShare'] * ipo['mySharesRequested']
            result = ipo
        elif path == 'investor/orders':
            placed = order(body['side'], body['quantity'], 0, body['limitPrice'], 101 + len(self.orders))
            self.orders.append(placed)
            if placed['side'] == 'Buy':
                self.wallet['balance'] -= placed['limitPrice'] * placed['quantity']
            result = {'order': placed}
        elif path.endswith('/cancel'):
            index = next(i for i, o in enumerate(self.orders) if str(o['id']) == path.split('/')[-2])
            result = self.orders.pop(index) | {'status':'Cancelled'}
        else:
            raise AssertionError(path)
        if self.drop:
            self.drop = False
            raise TimeoutError('lost response after accepted write')
        return copy.deepcopy(result)


class WorkerTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        for folder in ('state','plans','control'):
            (self.root / folder).mkdir()
        self.config = Config.example()
        self.bot = self.config.workers['maker-a']
        self.sim = Simulator()

    def tick(self):
        from market_bots.worker import Worker
        # Open/close the actual journal every tick, including after failed writes.
        with Journal(self.root / 'state', self.bot) as journal:
            return Worker(self.config, self.bot, self.sim, journal, self.root/'plans', self.root/'control').tick()

    def test_initial_deposit_replays_same_key_and_amount_across_restart(self):
        self.sim.drop = True
        with self.assertRaises(TimeoutError):
            self.tick()
        self.bot['initial_deposit'] *= 2
        self.tick()
        self.tick()
        self.assertEqual(len(self.sim.posts), 2)
        self.assertEqual(self.sim.posts[0], self.sim.posts[1])
        self.assertEqual(self.sim.wallet['balance'], 10000)

    def test_topups_bounded_and_loss_not_refunded(self):
        self.bot.update(topup=100, max_topups=2, reserve=12000, max_loss=200)
        for _ in range(5):
            self.tick()
        self.assertEqual(self.sim.wallet['balance'], 10200)
        self.sim.wallet['balance'] -= 201
        self.bot['max_topups'] += 1
        self.tick()
        self.assertEqual(len(self.sim.keys), 3)

    def assert_funding_quarantined(self, modify_reply):
        original = self.sim.post
        def bad_reply(path, body, guard):
            return modify_reply(original(path, body, guard))
        self.sim.post = bad_reply
        with self.assertRaises(ValueError):
            self.tick()
        self.sim.post = original
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(len(self.sim.posts), 1)
        self.assertEqual(len(self.sim.wallet['deposits']), 1)
        with Journal(self.root/'state', self.bot) as journal:
            self.assertEqual(journal.data['deposits_done'], 0)
            self.assertEqual(journal.data['funding'], self.sim.posts[0][1])

    def test_malformed_funding_receipt_blocks_new_actions_after_restart(self):
        self.assert_funding_quarantined(lambda receipt: {})

    def test_funding_receipt_must_match_own_wallet_reference(self):
        self.assert_funding_quarantined(lambda receipt: receipt | {'referenceId': 'other-reference'})

    def test_funding_receipt_amount_mismatch_stops_after_restart(self):
        self.assert_funding_quarantined(lambda receipt: receipt | {'amount': receipt['amount'] + 1})

    def test_preexisting_wallet_deposit_cannot_confirm_new_funding(self):
        self.tick()
        first = self.sim.wallet['deposits'][0].copy()
        self.bot.update(topup=first['amount'], max_topups=1, reserve=20000)
        original = self.sim.post
        def stale_receipt(path, body, guard):
            original(path, body, guard)
            return first
        self.sim.post = stale_receipt
        with self.assertRaises(ValueError):
            self.tick()
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(len(self.sim.posts), 2)

    def test_conflicting_bank_transfer_key_is_not_replayed_or_replaced(self):
        from market_bots.exchange import HttpFailure
        def conflict(path, body, guard):
            guard()
            self.sim.posts.append((path, body.copy()))
            raise HttpFailure(409, path)
        self.sim.post = conflict
        with self.assertRaises(HttpFailure):
            self.tick()
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(len(self.sim.posts), 1)

    def test_unparseable_funding_reply_blocks_after_restart(self):
        import json
        self.assert_funding_quarantined(lambda receipt: json.loads('{'))

    def test_invalid_persisted_funding_intents_never_reach_transport(self):
        valid = dict(method='BankTransfer', amount=30, idempotencyKey='python-investor-90001-deposit-0')
        for intent in [valid | {'method': 'Other'}, valid | {'idempotencyKey': ''},
                       valid | {'idempotencyKey': 'python-investor-90001-deposit-1'},
                       valid | {'idempotencyKey': 'python-investor-17-deposit-0'},
                       valid | {'amount': True}, {}, []]:
            with self.subTest(intent=intent):
                with Journal(self.root/'state', self.bot) as journal:
                    journal.save(funding=intent, funding_after=0)
                with self.assertRaises(ValueError):
                    self.tick()
                self.assertEqual(self.sim.posts, [])

    def test_stop_before_and_during_tick_prevents_any_funding(self):
        flag = self.root / 'control/STOP'
        flag.touch()
        self.tick()
        flag.unlink()
        self.sim.before_post = flag.touch
        with self.assertRaises(ValueError):
            self.tick()
        self.assertEqual(self.sim.posts, [])

    def test_every_open_ipo_frozen_even_if_first_application_reply_lost(self):
        from test_state import IPO
        self.tick()
        self.bot['reserve'] = 9900
        self.sim.ipos = [IPO | dict(id=i, status='Open', mySharesRequested=0) for i in (1, 2)]
        self.sim.ipos.append(IPO | dict(id=3, status='Upcoming', mySharesRequested=0))
        self.sim.drop = True
        with self.assertRaises(TimeoutError):
            self.tick()
        self.assertEqual(len(list((self.root/'plans').glob('ipo*.json'))), 2)
        self.tick()
        self.tick()
        self.assertEqual([x['mySharesRequested'] for x in self.sim.ipos], [7,3,0])
        self.assertEqual(self.sim.wallet['balance'], 9900)
        self.assertEqual([p for p,b in self.sim.posts].count('investor/ipos/apply'), 2)

    def test_regular_investor_applies_but_cannot_bypass_restricted_ipo(self):
        from market_bots.exchange import HttpFailure
        from test_state import IPO
        self.bot = self.config.workers['trend-a']
        self.tick()
        self.sim.ipos = [IPO | dict(id=i, status='Open', mySharesRequested=0) for i in (1,2)]
        orig = self.sim.post
        denied = []
        def restrict(path, body, guard):
            if body.get('ipoId') == 1:
                denied.append(1)
                raise HttpFailure(403, path)
            return orig(path, body, guard)
        self.sim.post = restrict
        for _ in range(4):
            self.tick()
        self.assertEqual(denied, [1])
        self.assertEqual(self.sim.ipos[0]['mySharesRequested'], 0)
        self.assertGreater(self.sim.ipos[1]['mySharesRequested'], 0)

    def test_identity_read_denied_does_not_permanently_skip_an_ipo(self):
        from market_bots.exchange import HttpFailure
        from test_state import IPO
        self.tick()
        self.sim.ipos = [IPO | dict(status='Open', mySharesRequested=0)]
        original = self.sim.post
        def identity_denied(path, body, guard):
            raise HttpFailure(403, 'auth/me')
        self.sim.post = identity_denied
        with self.assertRaises(HttpFailure):
            self.tick()
        self.sim.post = original
        self.tick()
        self.assertGreater(self.sim.ipos[0]['mySharesRequested'], 0)

    def test_funding_applications_and_orders_take_separate_ticks(self):
        from test_state import IPO
        self.list_stock()
        self.sim.ipos = [IPO | dict(id=i, status='Open', mySharesRequested=0) for i in (1, 2)]
        for expected in ('investor/wallet/deposit', 'investor/ipos/apply', 'investor/ipos/apply', 'investor/orders'):
            before = len(self.sim.posts)
            self.tick()
            self.assertEqual([p for p,b in self.sim.posts[before:]], [expected])

    def list_stock(self):
        self.sim.stocks = [dict(id=8, currentPrice=10)]
        self.sim.holdings = holdings(5)

    def test_two_sided_maker_and_stop_cancels_only_confirmed_managed_orders(self):
        self.list_stock()
        manual = order('Sell', 2, 1, oid=77) | {'stockId': 9}
        self.sim.orders = [manual]
        self.tick()
        self.tick()
        self.tick()
        quotes = [b for p,b in self.sim.posts if p == 'investor/orders']
        self.assertEqual({q['side'] for q in quotes}, {'Buy','Sell'})
        self.assertTrue(all(q['type'] == 'Limit' for q in quotes))
        (self.root/'control/STOP-maker-a').touch()
        for _ in range(3):
            self.tick()
        self.assertEqual(self.sim.orders, [manual])

    def test_ambiguous_order_quarantines_even_if_filled_before_restart(self):
        self.list_stock()
        self.tick()
        self.sim.drop = True
        with self.assertRaises(TimeoutError):
            self.tick()
        self.sim.orders.clear()
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(len([1 for p,b in self.sim.posts if p == 'investor/orders']), 1)

    def test_stale_price_or_inconsistent_book_never_submits_order(self):
        self.list_stock()
        self.tick()
        self.sim.history[0]['recordedAt'] = stamp(-86401)
        self.tick()
        self.sim.history[0]['recordedAt'] = stamp()
        self.sim.book['currentPrice'] = 12
        self.tick()
        self.assertEqual(len(self.sim.posts), 1)

    def test_ttl_reconciles_then_requotes_from_a_new_snapshot(self):
        self.list_stock()
        self.tick()
        self.tick()
        self.sim.orders[0]['createdAt'] = stamp(-1000)
        self.tick()
        self.assertEqual(self.sim.orders, [])
        self.tick()
        self.assertEqual(len(self.sim.orders), 1)

    def test_inconsistent_fill_confirmation_stays_quarantined(self):
        self.list_stock()
        self.tick()
        original = self.sim.post
        def malformed(path, body, guard):
            reply = original(path, body, guard)
            reply['order']['status'] = 'Filled'  # Zero filled is not a terminal confirmation.
            return reply
        self.sim.post = malformed
        with self.assertRaises(ValueError):
            self.tick()
        self.assertEqual(self.tick(), 'quarantined')
        self.assertEqual(len(self.sim.orders), 1)

    def test_expired_or_changing_account_snapshot_prevents_deposit(self):
        from unittest.mock import patch
        with patch('market_bots.worker.time.monotonic', side_effect=[100, 200]), self.assertRaises(ValueError):
            self.tick()
        original = self.sim.get
        def moving(path):
            if path == 'investor/wallet':
                self.sim.wallet['balance'] += 1
            return original(path)
        self.sim.get = moving
        with self.assertRaises(ValueError):
            self.tick()
        self.assertFalse(self.sim.posts)
