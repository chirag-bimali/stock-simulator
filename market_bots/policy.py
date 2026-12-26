"""Pure investor decisions; all money and prices stay decimal until the HTTP boundary."""
from decimal import Decimal as D, ROUND_CEILING, ROUND_FLOOR

from .fleet import integer

CENT = D('0.01')


def amount(value, *, zero=False):
    if type(value) not in (int, D) or not D(value).is_finite() or value < 0 or (not zero and value == 0):
        raise ValueError('invalid simulator amount')
    return D(value)


def shares(value, minimum=0):
    return integer(value, minimum, 2**63 - 1)


def by_id(rows, key='id'):
    if not isinstance(rows, list):
        raise ValueError('expected simulator list')
    result = {integer(row[key], 1, 2147483647): row for row in rows}
    if len(result) != len(rows):
        raise ValueError('duplicate simulator row')
    return result


class Account:
    def __init__(self, wallet, portfolio, orders, ipos):
        self.cash = amount(wallet['balance'], zero=True)  # Buys and IPOs already debited.
        self.deposits = by_id(wallet['deposits'])
        self.holdings = by_id(portfolio['holdings'], 'stockId')
        self.orders, self.ipos = by_id(orders), by_id(ipos)
        self.equity = self.cash
        self.reserved = {}
        for h in self.holdings.values():
            self.equity += shares(h['quantity'], 1) * amount(h['currentPrice'])
        for o in self.orders.values():
            if o['status'] not in ('Open', 'PartiallyFilled') or o['type'] != 'Limit' or o['side'] not in ('Buy', 'Sell'):
                raise ValueError('unexpected open order')
            key = (integer(o['stockId'], 1, 2147483647), o['side'])
            remaining = shares(o['quantity'], 1) - shares(o['filledQuantity'])
            if remaining <= 0:
                raise ValueError('invalid remaining shares')
            self.reserved[key] = self.reserved.get(key, 0) + remaining
            if o['side'] == 'Buy':
                self.equity += remaining * amount(o['limitPrice'])
        for ipo in self.ipos.values():
            if ipo['status'] not in ('Open', 'Upcoming', 'Allotted', 'Closed'):
                raise ValueError('unknown public IPO state')
            if ipo['status'] == 'Open':
                self.equity += shares(ipo['mySharesRequested']) * amount(ipo['pricePerShare'])

    def owned(self, sid):
        return self.holdings[sid]['quantity'] if sid in self.holdings else 0

    def size(self, bot, sid, side, price):
        if len(self.orders) >= bot['max_orders']:
            return 0
        held = self.owned(sid)
        reserved = self.reserved.get((sid, side), 0)
        if side == 'Sell':
            available = held - reserved
        else:
            available = min((self.cash - bot['reserve']) // price, bot['max_position'] - held - reserved)
        return max(0, int(min(available, bot['order_shares'], D(bot['order_value']) // price)))


def loss_basis(account, prior):
    """Raise the prior equity peak by new deposits, never by transfers into reservations."""
    receipts = account.deposits
    latest = max(receipts, default=0)
    if prior is None:
        peak = account.equity
    else:
        previous = prior['last_deposit']
        if (previous and previous not in receipts) or (not previous and len(receipts) >= 50):
            raise ValueError('wallet deposit history gap; cannot compute loss safely')
        credits = sum(amount(d['amount']) for i, d in receipts.items() if i > previous and d['status'] == 'Completed')
        peak = max(account.equity, D(prior['peak']) + credits)
    return {'peak': str(peak), 'last_deposit': latest}, peak - account.equity


def prices(bot, book, history, inventory, chance):
    last = amount(book['currentPrice'])
    bids = [amount(level['price']) for level in book['buys']]
    asks = [amount(level['price']) for level in book['sells']]
    for level in book['buys'] + book['sells']:
        shares(level['quantity'], 1)
    bid, ask = max(bids, default=None), min(asks, default=None)
    if bid and ask and bid >= ask:
        return []
    mean = sum(history) / len(history)
    style = bot['strategy']
    if style == 'maker':
        # Widen on volatile or wide books. Higher inventory lowers both prices.
        gap = (ask - bid) / 2 if ask and bid else 0
        width = max(CENT, last * D('.003'), min(last * D('.03'), max(abs(last - mean), gap)))
        center = last + width * (D('.5') - min(D(1), D(inventory) / bot['max_position']))
        buy, sell = center - width, center + width
        if ask:
            buy = min(buy, ask - CENT)
        if bid:
            sell = max(sell, bid + CENT)
        return [(s, p) for s, p in [('Buy', buy.quantize(CENT, rounding=ROUND_FLOOR)),
                                    ('Sell', sell.quantize(CENT, rounding=ROUND_CEILING))] if p > 0]
    if style == 'long-term':
        side = 'Buy' if last <= mean else None
    elif style == 'trend':
        side = 'Buy' if last > mean else 'Sell' if last < mean else None
    elif style == 'bargain':
        side = 'Buy' if last < mean * D('.99') else 'Sell' if last > mean * D('1.01') else None
    else:
        side = 'Buy' if chance < .125 else 'Sell' if chance < .25 else None
    if not side:
        return []
    # Participate near the touch, but never chase a distant quote.
    price = (min(ask or last, last * D('1.01')) if side == 'Buy' else max(bid or last, last * D('.99')))
    price = price.quantize(CENT, rounding=ROUND_FLOOR if side == 'Buy' else ROUND_CEILING)
    return [(side, price)] if price > 0 else []
