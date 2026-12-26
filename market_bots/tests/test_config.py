import copy
import unittest
from importlib.util import find_spec


class FleetTests(unittest.TestCase):
    def test_isolated_profile_services(self):
        self.assertIsNotNone(find_spec('market_bots.fleet'), 'fleet generator missing')
        from market_bots.fleet import Config, overlay
        config = Config.example()
        plan = overlay(config, './market_bots/example.json')
        bots = [s for k, s in plan['services'].items() if k != 'api']
        self.assertEqual(len(bots), len(config.workers))
        self.assertGreater(len(bots), 1)
        self.assertEqual(len({s['image'] for s in bots}), 1)
        self.assertEqual(len({s['secrets'][0]['source'] for s in bots}), len(bots))
        for s in bots:
            self.assertEqual(s['profiles'], ['python-market-bots'])
            self.assertEqual(s['networks'], ['bot-api'])
            self.assertEqual(s['cap_drop'], ['ALL'])
            self.assertTrue(s['read_only'])
            self.assertNotIn('environment', s)
            self.assertEqual(len(s['secrets']), 1)

    def test_invalid_fleet_fails_before_render(self):
        from market_bots.fleet import Config
        for change in ({'reserve': -1}, {'url': 'https://other.invalid'},
                       {'strategy': 'other'}, {'interval': True}, {'max_loss': 0}):
            data = copy.deepcopy(Config.example().raw)
            data['workers'][0].update(change)
            with self.subTest(change=change), self.assertRaises(ValueError):
                Config(data)
        for key in ('id', 'email', 'name'):
            data = copy.deepcopy(Config.example().raw)
            data['workers'][1][key] = data['workers'][0][key]
            with self.assertRaises(ValueError):
                Config(data)
