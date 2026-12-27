"""The simulator has one destination. No proxies, redirects, provider calls or retries."""
from decimal import Decimal
from email.utils import parsedate_to_datetime
from http.client import HTTPConnection
import json
import re
import time

READ = re.compile(r'auth/me|investor/(?:orders/open|wallet|ipos|portfolio)|market/stocks(?:/[1-9][0-9]*/(?:orderbook|history))?')
WRITE = re.compile(r'investor/(?:orders|orders/[1-9][0-9]*/cancel|ipos/apply)')


class HttpFailure(Exception):
    def __init__(self, status, path):
        super().__init__(f'simulator HTTP {status}')
        self.status = status
        self.path = path


def json_number(value):
    if not isinstance(value, Decimal):
        raise TypeError('not a decimal')
    number = float(value)
    if Decimal(str(number)) != value:
        raise ValueError('amount not representable on wire')
    return number


class Exchange:
    def __init__(self, bot, password):
        self.bot, self.password, self.token = bot, password, None

    def _request(self, method, path, body=None):
        conn = HTTPConnection('api', 5080, timeout=4)
        headers = {'Accept': 'application/json', 'Cache-Control': 'no-cache'}
        payload = None
        if body is not None:
            headers['Content-Type'] = 'application/json'
            payload = json.dumps(body, default=json_number, allow_nan=False).encode()
        if self.token:
            headers['Authorization'] = 'Bearer ' + self.token
        try:
            conn.request(method, '/api/' + path, payload, headers)
            response = conn.getresponse()
            if response.status == 401:
                self.token = None
            if response.status != 200:
                raise HttpFailure(response.status, path)
            data = response.read(4 * 1024 * 1024 + 1)
            stamp = parsedate_to_datetime(response.getheader('Date') or '').timestamp()
            if not -1 <= time.time() - stamp <= self.bot['snapshot_age'] or len(data) > 4 * 1024 * 1024:
                raise ValueError('stale or oversize response')
            return json.loads(data, parse_float=Decimal, parse_constant=reject_constant)
        finally:
            conn.close()

    def _identity(self, me):
        if (type(me['id']) is not int or me['id'] != self.bot['id'] or me['email'] != self.bot['email']
                or me['role'] != 'Investor' or me['isBot'] is not False or me.get('isAutomated') is not True):
            self.token = None
            raise ValueError('dedicated investor identity mismatch')

    def verify(self):
        if not self.token:
            login = self._request('POST', 'auth/login', {'email': self.bot['email'], 'password': self.password})
            self._identity(login['user'])
            if not isinstance(login['token'], str) or not login['token']:
                raise ValueError('missing token')
            self.token = login['token']
        self._identity(self.get('auth/me'))

    def get(self, path):
        if not READ.fullmatch(path):
            raise ValueError('read outside simulator contract')
        return self._request('GET', path)

    def post(self, path, body, guard):
        if not WRITE.fullmatch(path):
            raise ValueError('write outside investor contract')
        self.verify()
        guard()  # Final age/STOP check after identity lookup, before any mutation.
        return self._request('POST', path, body)


def reject_constant(value):
    raise ValueError('non-finite number in simulator response')
