import json
from datetime import datetime, timedelta, timezone
from email.utils import format_datetime
from http.client import HTTPConnection
from http.server import BaseHTTPRequestHandler, HTTPServer
from threading import Thread
import unittest
from unittest.mock import patch

from market_bots.fleet import Config


class ExchangeTests(unittest.TestCase):
    def setUp(self):
        from market_bots.exchange import Exchange
        self.bot = Config.example().workers['maker-a']
        self.me = dict(id=self.bot['id'], email=self.bot['email'], role='Investor', isBot=False, isAutomated=True)
        self.seen = []
        self.age = 0
        self.redirect = False
        fixture = self

        class Handler(BaseHTTPRequestHandler):
            def do_GET(self):
                fixture.seen.append((self.command, self.path, self.headers.get('Authorization')))
                self.send_response_only(302 if fixture.redirect else 200)
                self.send_header('Location', 'http://example.invalid/no')
                self.send_header('Date', format_datetime(datetime.now(timezone.utc) - timedelta(seconds=fixture.age)))
                self.end_headers()
                if self.path == '/api/auth/login':
                    body = {'token': 'fixture-token', 'user': fixture.me}
                else:
                    body = fixture.me
                self.wfile.write(json.dumps(body).encode())

            do_POST = do_GET

            def log_message(self, *args):
                pass

        server = HTTPServer(('127.0.0.1', 0), Handler)
        thread = Thread(target=server.serve_forever, kwargs={'poll_interval': 0.01})
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(thread.join)
        self.addCleanup(server.shutdown)

        def connect(host, port, timeout):
            self.assertEqual((host, port), ('api', 5080))
            return HTTPConnection(*server.server_address, timeout=timeout)

        patcher = patch('market_bots.exchange.HTTPConnection', side_effect=connect)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.api = Exchange(self.bot, 'fixture-only')

    def test_only_named_investor_can_mutate(self):
        self.api.verify()
        self.assertEqual(self.seen[-1], ('GET', '/api/auth/me', 'Bearer fixture-token'))
        for field, value in [('role', 'Officer'), ('email', 'other@example.invalid'), ('id', 3), ('isBot', True), ('isAutomated', False)]:
            old = self.me[field]
            self.me[field] = value
            with self.assertRaises(ValueError):
                self.api.post('investor/orders', {}, lambda: None)
            self.me[field] = old
        self.assertNotIn('/api/investor/orders', [p for _, p, _ in self.seen])

    def test_no_privileged_or_absolute_routes(self):
        for path in ('investor/wallet/deposit', 'admin/users', '//elsewhere', 'auth/register', 'investor/../officer/ipos', 'investor/ipos/1/allot'):
            with self.assertRaises(ValueError):
                self.api.post(path, {}, lambda: None)
        self.assertEqual(self.seen, [])

    def test_no_stale_response_or_redirect(self):
        from market_bots.exchange import HttpFailure
        self.age = 120
        with self.assertRaises(ValueError):
            self.api.verify()
        self.age, self.redirect = 0, True
        with self.assertRaises(HttpFailure):
            self.api.verify()
        self.assertEqual([p for _, p, _ in self.seen], ['/api/auth/login'] * 2)
