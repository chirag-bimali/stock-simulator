"""One exclusive investor, one snapshot, at most one financial action per tick."""
import argparse
from datetime import datetime
from http.client import HTTPException
from pathlib import Path
import random
import time

from .exchange import Exchange, HttpFailure
from .fleet import Config, LIMITS, integer
from .store import Journal, quota
from .policy import Account, amount, by_id, loss_basis, prices, shares


def timestamp(text):
    value = datetime.fromisoformat(text)
    if value.tzinfo is None:
        raise ValueError('simulator timestamp lacks timezone')
    return value.timestamp()


class Worker:
    def __init__(self, config, bot, api, journal, plans, control):
        self.config, self.bot, self.api = config, bot, api
        self.journal, self.plans, self.control = journal, plans, control

    @property
    def data(self):
        return self.journal.data

    def stopped(self):
        # An inaccessible/missing control mount raises, never means "run".
        names = {p.name for p in self.control.iterdir()}
        return 'STOP' in names or ('STOP-' + self.bot['name']) in names

    def fresh(self):
        if time.monotonic() - self.started > self.bot['snapshot_age']:
            raise ValueError('snapshot expired')

    def guard(self):
        self.fresh()
        if self.stopped():
            raise ValueError('stop requested')

    def tick(self):
        self.started = time.monotonic()
        self.api.verify()
        orders = self.api.get('investor/orders/open')
        open_ids = by_id(orders)
        managed = [oid for oid in self.data['managed'] if oid in open_ids]
        if managed != self.data['managed']:
            self.journal.save(managed=managed)
        if self.stopped() or self.data.get('loss_stop') or self.quarantined():
            return self.drain(managed)
        wallet = self.api.get('investor/wallet')
        portfolio = self.api.get('investor/portfolio')
        ipos = self.api.get('investor/ipos')
        if orders != self.api.get('investor/orders/open') or wallet != self.api.get('investor/wallet'):
            raise ValueError('account changed during snapshot')
        self.guard()
        account = Account(wallet, portfolio, orders, ipos)
        basis, loss = loss_basis(account, self.data.get('basis'))
        if loss >= self.bot['max_loss']:
            self.journal.save(loss_stop=True)
            return self.drain(managed)
        if basis != self.data.get('basis'):
            self.journal.save(basis=basis)
        application = self.next_application(account)
        if self.fund(account):
            return 'deposit confirmed'
        if application is not None:
            return self.apply(application)
        return self.trade(account)

    def next_application(self, account):
        # Freeze every open offering before selecting one. The investor view includes
        # this account's applications, including a POST accepted before a lost reply.
        candidates = []
        available = max(0, account.cash - self.bot['reserve'])
        for ipo_id, ipo in sorted(account.ipos.items()):
            if ipo['status'] != 'Open':
                continue
            seat = quota(self.plans, self.config, self.bot, ipo)
            if ipo['mySharesRequested'] or ipo_id in self.data['denied_ipos']:
                continue
            size = int(min(seat, self.bot['ipo_shares'], self.bot['max_position'],
                           available // amount(ipo['pricePerShare'])))
            if size > 0:
                candidates.append({'ipoId': ipo_id, 'sharesRequested': size})
        if not candidates:
            return None
        last = self.data.get('last_ipo', 0)
        return next((row for row in candidates if row['ipoId'] > last), candidates[0])

    def apply(self, application):
        ipo_id = application['ipoId']
        self.journal.save(last_ipo=ipo_id)
        try:
            receipt = self.api.post('investor/ipos/apply', application, self.guard)
        except HttpFailure as exc:
            if exc.path != 'investor/ipos/apply' or exc.status != 403:
                raise
            self.journal.save(denied_ipos=self.data['denied_ipos'] + [ipo_id])
            return 'IPO not permitted'
        if (integer(receipt['id'], 1, 2147483647) != ipo_id or
                shares(receipt['mySharesRequested'], 1) != application['sharesRequested']):
            raise ValueError('IPO application receipt mismatch')
        return 'IPO application confirmed'

    def trade(self, account):
        for oid in self.data['managed']:
            if time.time() - timestamp(account.orders[oid]['createdAt']) >= self.bot['order_ttl']:
                return self.drain([oid])
        stocks = by_id(self.api.get('market/stocks'))
        if not stocks or len(account.orders) >= self.bot['max_orders']:
            return 'idle'
        ids = sorted(stocks)
        index = self.data['cursor'] % len(ids)
        sid = ids[index]
        self.journal.save(cursor=(index + 1) % len(ids))
        book = self.api.get(f'market/stocks/{sid}/orderbook')
        history = self.api.get(f'market/stocks/{sid}/history')
        now = time.time()
        points = [(timestamp(row['recordedAt']), amount(row['price'])) for row in history]
        if points != sorted(points, key=lambda x: x[0]) or any(t > now + 1 for t, _ in points):
            raise ValueError('invalid price history timestamps')
        recent = [p for t, p in points if now - t <= self.bot['price_age']]
        if (not recent or book['stockId'] != sid or recent[-1] != amount(book['currentPrice'])
                or recent[-1] != amount(stocks[sid]['currentPrice'])):
            return 'no fresh consistent quote'
        inventory = account.owned(sid) + account.reserved.get((sid, 'Buy'), 0)
        for side, price in prices(self.bot, book, recent, inventory, random.random()):
            # Never stack quotes on an existing order, including unmanaged orders.
            if (sid, side) in account.reserved:
                continue
            size = account.size(self.bot, sid, side, price)
            if size:
                return self.place(dict(stockId=sid, type='Limit', side=side, quantity=size, limitPrice=price),
                                  account, points[-1][0])
        return 'idle'

    def place(self, request, account, price_time):
        def before_send():
            self.guard()
            if time.time() - price_time > self.bot['price_age']:
                raise ValueError('price expired before submit')
            self.journal.save(pending=request | {'limitPrice': str(request['limitPrice']), 'sentAt': time.time()})

        reply = self.api.post('investor/orders', request, before_send)['order']
        oid = integer(reply['id'], 1, 2147483647)
        filled = shares(reply['filledQuantity'])
        expected = 'Open' if not filled else 'Filled' if filled == request['quantity'] else 'PartiallyFilled'
        if (oid in account.orders or any(reply[k] != v for k, v in request.items()) or
                reply['status'] != expected or filled > request['quantity']):
            raise ValueError('ambiguous order confirmation')
        managed = self.data['managed'] + ([oid] if reply['status'] != 'Filled' else [])
        self.journal.save(pending=None, managed=managed)
        return 'order confirmed'

    def drain(self, managed):
        if managed:
            oid = managed[0]
            self.api.post(f'investor/orders/{oid}/cancel', {}, self.fresh)
            return 'cancel requested'  # Next open-order read establishes final status.
        return 'quarantined' if self.quarantined() else 'stopped'

    def quarantined(self):
        return self.data['pending'] is not None or self.data.get('funding_stop', False)

    def fund(self, account):
        payment = self.data['funding']
        done = integer(self.data['deposits_done'], 0, 1 + LIMITS['max_topups'][1])
        key = f"python-investor-{self.bot['id']}-deposit-{done}"
        if payment is None:
            if done == 0:
                value = self.bot['initial_deposit']
            elif account.cash < self.bot['reserve'] and done <= self.bot['max_topups']:
                value = self.bot['topup']
            else:
                return False
            # Sequence and amount are fixed before attempting POST, even on timeout.
            payment = {'method': 'BankTransfer', 'amount': value, 'idempotencyKey': key}
            self.journal.save(funding=payment, funding_after=max(account.deposits, default=0))
        if (not isinstance(payment, dict) or set(payment) != {'amount', 'method', 'idempotencyKey'}
                or payment['method'] != 'BankTransfer' or payment['idempotencyKey'] != key
                or done > LIMITS['max_topups'][1]):
            raise ValueError('invalid persisted funding intent')
        integer(payment['amount'], *LIMITS['initial_deposit'])
        prior_id = integer(self.data.get('funding_after'), 0, 2147483647)

        sent = False

        def before_send():
            nonlocal sent
            self.guard()
            sent = True

        try:
            receipt = self.api.post('investor/wallet/deposit', payment, before_send)
            self.check_deposit(payment, receipt, prior_id)
        except HttpFailure as exc:
            if exc.path == 'investor/wallet/deposit' and exc.status == 409:
                self.journal.save(funding_stop=True)
            raise
        except (KeyError, TypeError, ValueError) as exc:
            # A timeout is replayable with this exact key. An inconsistent success
            # response is not evidence that funding completed; keep the intent for review.
            if sent:
                self.journal.save(funding_stop=True)
            raise ValueError('funding not confirmed') from exc
        self.journal.save(funding=None, funding_after=None, deposits_done=done + 1)
        return True

    def check_deposit(self, payment, receipt, prior_id):
        oid = integer(receipt['id'], prior_id + 1, 2147483647)
        ref = receipt['referenceId']
        if (receipt['method'] != 'BankTransfer' or receipt['status'] != 'Completed'
                or amount(receipt['amount']) != payment['amount'] or not isinstance(ref, str) or not ref.strip()):
            raise ValueError('invalid deposit receipt')
        deposits = by_id(self.api.get('investor/wallet')['deposits'])
        entry = deposits[oid]
        if (entry['referenceId'] != ref or entry['method'] != receipt['method'] or
                entry['status'] != receipt['status'] or amount(entry['amount']) != payment['amount']):
            raise ValueError('receipt does not match investor wallet')


def main():
    parser = argparse.ArgumentParser(description='Run one dedicated simulation investor.')
    parser.add_argument('name')
    parser.add_argument('--config', type=Path, default=Path('/fleet.json'))
    parser.add_argument('--check', action='store_true', help='validate only; no secrets, state, or network')
    args = parser.parse_args()
    config = Config.load(args.config)
    if args.name not in config.workers:
        parser.error('unknown investor name')
    bot = config.workers[args.name]
    if args.check:
        print(f'{args.name}: configuration valid')
        return
    password = Path('/run/secrets/password').read_text().rstrip('\r\n')
    if not password:
        raise ValueError('empty worker secret')
    with Journal(Path('/state'), bot) as journal:
        worker = Worker(config, bot, Exchange(bot, password), journal, Path('/plans'), Path('/control'))
        while True:
            try:
                result = worker.tick()
            except (OSError, ValueError, KeyError, TypeError, ArithmeticError, HTTPException, HttpFailure) as exc:
                # Never log a body, a token, a password, or even an arbitrary exception message.
                result = f'no further action: {type(exc).__name__}'
                if isinstance(exc, HttpFailure):
                    result += f' {exc.status}'
            print(f'{args.name}: {result}', flush=True)
            delay = 1 if result == 'cancel requested' else bot['interval']
            for _ in range(delay):
                time.sleep(1)
                if result not in ('stopped', 'quarantined') and worker.stopped():
                    break


if __name__ == '__main__':
    main()
