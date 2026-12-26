import unittest
from decimal import Decimal as D
from datetime import datetime, timezone

from market_bots.fleet import Config


def order(side='Buy', qty=6, filled=2, price=10, oid=1):
    return dict(id=oid, stockId=8, side=side, status='PartiallyFilled' if filled else 'Open',
                type='Limit', quantity=qty, filledQuantity=filled, limitPrice=price,
                createdAt=datetime.now(timezone.utc).isoformat())


def holdings(n):
    return {'holdings': [dict(stockId=8, quantity=n, currentPrice=10)] if n else []}


class RiskTests(unittest.TestCase):
    def test_partial_reservations_in_equity_and_position_headroom(self):
        from market_bots.policy import Account
        b = Config.example().workers['maker-a'] | dict(reserve=60, max_position=13, order_shares=50)
        account = Account({'balance':100,'deposits':[]}, holdings(8),
                          [order(), order('Sell', 8, 2, oid=2)],
                          [dict(id=4, status='Open', mySharesRequested=3, pricePerShare=10)])
        self.assertEqual(account.equity, 250)  # cash + stock + buy hold + IPO hold
        self.assertEqual(account.size(b, 8, 'Buy', D(10)), 1)
        self.assertEqual(account.size(b, 8, 'Sell', D(10)), 2)
        self.assertEqual(account.size(b | {'reserve':100}, 8, 'Buy', D(10)), 0)
        self.assertEqual(account.size(b | {'max_orders':2}, 8, 'Sell', D(10)), 0)

    def test_deposits_never_hide_a_drawdown_and_gaps_block(self):
        from market_bots.policy import Account, loss_basis
        def account(balance, ids):
            return Account({'balance':balance, 'deposits':[dict(id=i, amount=100, status='Completed') for i in ids]},
                           holdings(0), [], [])
        baseline, loss = loss_basis(account(1000, [1]), None)
        updated, loss = loss_basis(account(1001, [2,1]), baseline)
        self.assertEqual(loss, 99)
        self.assertEqual(loss_basis(account(1001, [2,1]), updated)[1], 99)
        with self.assertRaises(ValueError):
            loss_basis(account(1001, list(range(52, 2, -1))), baseline)

    def test_maker_quotes_shift_with_inventory_and_remain_passive(self):
        from market_bots.policy import prices
        b = Config.example().workers['maker-a']
        book = {'currentPrice':10, 'buys':[{'price':9,'quantity':2}], 'sells':[{'price':11,'quantity':4}]}
        empty = dict(prices(b, book, [D(10)] * 4, 0, 0.1))
        full = dict(prices(b, book, [D(10)] * 4, b['max_position'], 0.1))
        self.assertLess(full['Buy'], empty['Buy'])
        self.assertLess(full['Sell'], empty['Sell'])
        self.assertLess(empty['Buy'], empty['Sell'])
        for quotes in (empty, full):
            self.assertLess(quotes['Buy'], 11)
            self.assertGreater(quotes['Sell'], 9)

    def test_regular_signals_are_distinct_and_can_abstain(self):
        from market_bots.policy import prices
        b = Config.example().workers['maker-a']
        book = dict(currentPrice=10, buys=[], sells=[])
        def sides(style, series, chance=0.1):
            return [s for s,p in prices(b | {'strategy':style}, book, list(map(D, series)), 0, chance)]
        self.assertEqual(sides('trend', [9,10]), ['Buy'])
        self.assertEqual(sides('bargain', [9,10]), ['Sell'])
        self.assertEqual(sides('long-term', [10,10]), ['Buy'])
        self.assertEqual(sides('occasional', [10,10], 0.9), [])
