"""Validate the entire fleet before rendering or running any one investor."""
import argparse
import json
from pathlib import Path
import re

LIMITS = {
    'initial_deposit': (1, 1000000000), 'reserve': (0, 1000000000),
    'topup': (0, 1000000000), 'max_topups': (0, 1000),
    'ipo_shares': (0, 1000000), 'max_position': (1, 1000000),
    'order_shares': (1, 1000000), 'order_value': (1, 1000000000),
    'max_orders': (1, 100), 'max_loss': (1, 1000000000),
    'interval': (1, 86400), 'order_ttl': (1, 604800),
    'snapshot_age': (1, 60), 'price_age': (1, 86400),
}


def integer(value, low, high):
    if type(value) is not int or not low <= value <= high:
        raise ValueError('integer outside allowed range')
    return value


class Config:
    def __init__(self, data):
        if data.keys() - {'defaults', 'workers', 'maker_percent', 'regular_percent'}:
            raise ValueError('unknown fleet setting')
        self.raw = data
        self.percent = {g: integer(data.get(g + '_percent', n), 0, 100)
                        for g, n in [('maker', 20), ('regular', 30)]}
        if sum(self.percent.values()) > 100 or set(data['defaults']) != LIMITS.keys():
            raise ValueError('invalid defaults or combined IPO percentage')
        self.workers = {}
        ids, emails = set(), set()
        for entry in data['workers']:
            bot = data['defaults'] | entry
            if set(bot) != LIMITS.keys() | {'id', 'email', 'name', 'strategy'}:
                raise ValueError('unexpected or missing worker setting')
            for k, bounds in LIMITS.items():
                integer(bot[k], *bounds)
            uid = integer(bot['id'], 1, 2147483647)
            name, email = bot['name'], bot['email']
            if not re.fullmatch(r'[a-z][a-z0-9-]{0,39}', name) or not re.fullmatch(
                    r'[^\s@]+@[^\s@]+', email) or email != email.lower():
                raise ValueError('invalid worker name or email')
            if uid in ids or email in emails or name in self.workers:
                raise ValueError('duplicate identity')
            if bot['strategy'] not in {'maker', 'long-term', 'trend', 'bargain', 'occasional'}:
                raise ValueError('unknown strategy')
            if bool(bot['topup']) != bool(bot['max_topups']):
                raise ValueError('set both topup and max_topups or neither')
            self.workers[name] = bot
            emails.add(email)
            ids.add(uid)
        if not self.workers:
            raise ValueError('empty fleet')

    @classmethod
    def load(cls, path):
        return cls(json.loads(Path(path).read_text()))

    @classmethod
    def example(cls):
        return cls.load(Path(__file__).with_name('example.json'))


def overlay(config, config_path):
    # The API is the only exchange container on this internal network.
    services = {'api': {'networks': ['bot-api']}}
    volumes = {'bot-ipo-plans': {}}
    secrets = {}
    for name in sorted(config.workers):
        worker = 'bot-' + name
        state = 'bot-investor-' + str(config.workers[name]['id']) + '-state'
        volumes[state] = {}
        secrets[worker] = {'file': './market_bots/local/secrets/' + name}
        services[worker] = {
            'profiles': ['python-market-bots'], 'image': 'stock-playground-python-bots:local',
            'build': {'context': './market_bots'}, 'command': [name],
            'restart': 'unless-stopped', 'depends_on': ['api'], 'networks': ['bot-api'],
            'user': '10001:10001', 'read_only': True, 'cap_drop': ['ALL'],
            'security_opt': ['no-new-privileges:true'],
            'secrets': [{'source': worker, 'target': 'password'}],
            'volumes': [state + ':/state', 'bot-ipo-plans:/plans',
                        {'type': 'bind', 'source': config_path, 'target': '/fleet.json',
                         'read_only': True, 'bind': {'create_host_path': False}},
                        {'type': 'bind', 'source': './market_bots/local/control',
                         'target': '/control', 'read_only': True,
                         'bind': {'create_host_path': False}}],
        }
    return {'services': services, 'volumes': volumes, 'secrets': secrets,
            'networks': {'bot-api': {'internal': True}}}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description='Print the opt-in Compose overlay as JSON (valid YAML).')
    parser.add_argument('config', type=Path)
    args = parser.parse_args()
    print(json.dumps(overlay(Config.load(args.config), str(args.config.resolve())), indent=2))
