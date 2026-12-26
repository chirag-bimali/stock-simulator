import subprocess
import sys
import unittest


class EntryTests(unittest.TestCase):
    def run_check(self, worker):
        return subprocess.run([sys.executable, '-B', '-m', 'market_bots.worker', '--check', '--config',
                               'market_bots/example.json', worker], capture_output=True, text=True)

    def test_validate_one_worker_without_secrets_or_exchange(self):
        result = self.run_check('maker-a')
        self.assertEqual(result.returncode, 0)
        self.assertIn('maker-a: configuration valid', result.stdout)

    def test_unconfigured_worker_rejected(self):
        self.assertNotEqual(self.run_check('missing').returncode, 0)
