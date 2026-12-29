import importlib.util
import pathlib
import subprocess
import types
import unittest
from unittest.mock import patch

spec=importlib.util.spec_from_file_location('release',pathlib.Path(__file__).with_name('eta-hybrid-release.py'))
release=importlib.util.module_from_spec(spec);spec.loader.exec_module(release)

def container(image='candidate', running=True, restart=0, oom=False, status=None):
    return {'Image': image,
            'State': {'Running': running, 'OOMKilled': oom,
                      'Status': status or ('running' if running else 'exited'),
                      'ExitCode': 0 if running else 1},
            'RestartCount': restart}

class Relogio:
    def __init__(self, passo=2):
        self.agora = 0.0
        self.passo = passo
    def monotonic(self):
        return self.agora
    def sleep(self, segundos):
        self.agora += max(segundos, self.passo)

class HybridReleaseTests(unittest.TestCase):
    def test_up_only_recreates_api_without_build_pull_or_dependencies(self):
        with patch.object(release,'run') as run:
            release.up(pathlib.Path('/private/config.json'))
        args=run.call_args.args[0]
        self.assertEqual(['up','-d','--no-deps','--no-build','--pull','never','api'],args[-7:])
        self.assertEqual(300, run.call_args.args[1])

    def test_health_requires_three_successes_of_exact_image_without_oom_restart(self):
        good=container(); bad=container('previous')
        relogio=Relogio()
        with patch.object(release,'inspect',side_effect=[bad,good,good,good]) as inspect, \
             patch.object(release,'run',return_value='200'), \
             patch.object(release,'time',relogio):
            release.healthy('candidate')
        self.assertEqual(4,inspect.call_count)

    def test_health_tolerates_transient_inspect_during_recreate(self):
        # Regressao runs 480/482: inspect fora do try derrubava o deploy
        # com CalledProcessError seco enquanto o Compose recriava.
        erro=subprocess.CalledProcessError(1,['docker','inspect'])
        relogio=Relogio()
        with patch.object(release,'inspect',side_effect=[erro,erro,container(),container(),container()]), \
             patch.object(release,'run',return_value='200'), \
             patch.object(release,'time',relogio):
            release.healthy('candidate')

    def test_health_rejects_restart_even_with_http_success(self):
        relogio=Relogio()
        with patch.object(release,'inspect',return_value=container(restart=1)), \
             patch.object(release,'run',return_value='log'), \
             patch.object(release,'time',relogio):
            with self.assertRaisesRegex(AssertionError,'reiniciou'):
                release.healthy('candidate')

    def test_health_fails_fast_on_exited_container_with_sanitized_logs(self):
        relogio=Relogio()
        logs='startup\npassword=segredo123 token: abc https://x.test/?key=segredo\ncrash'
        with patch.object(release,'inspect',return_value=container(running=False)), \
             patch.object(release,'run',return_value=logs), \
             patch.object(release,'time',relogio), \
             patch.object(release,'log') as log:
            with self.assertRaisesRegex(AssertionError,'parou durante o startup'):
                release.healthy('candidate')
        texto='\n'.join(str(c.args[0]) for c in log.call_args_list)
        self.assertIn('crash',texto)
        self.assertNotIn('segredo123',texto)
        self.assertNotIn('abc',texto)
        self.assertNotIn('key=segredo',texto)

    def test_health_extends_only_when_alive_under_io_pressure(self):
        relogio=Relogio(passo=10)
        def run(args, timeout=120):
            if args[0]=='curl':
                return '200' if relogio.agora>=50 else '503'
            return 'mesma cauda'
        with patch.object(release,'inspect',return_value=container()), \
             patch.object(release,'run',side_effect=run), \
             patch.object(release,'_pressao_io',return_value=80.0), \
             patch.object(release,'time',relogio), \
             patch.object(release,'log') as log:
            release.healthy('candidate',timeout_base=30,timeout_maximo=90)
        self.assertTrue(any('prazo estendido' in str(c.args[0]) for c in log.call_args_list))

    def test_health_does_not_extend_silent_startup_without_pressure(self):
        relogio=Relogio(passo=10)
        def run(args, timeout=120):
            return '503' if args[0]=='curl' else 'mesma cauda'
        with patch.object(release,'inspect',return_value=container()), \
             patch.object(release,'run',side_effect=run), \
             patch.object(release,'_pressao_io',return_value=0.0), \
             patch.object(release,'time',relogio), \
             patch.object(release,'log'):
            with self.assertRaisesRegex(AssertionError,'timeout de startup'):
                release.healthy('candidate',timeout_base=30,timeout_maximo=90)
        self.assertLessEqual(relogio.agora,40)

    def test_rollback_failure_names_candidate_and_rollback_causes(self):
        with patch.object(release,'up'), \
             patch.object(release,'healthy',side_effect=AssertionError('health anterior timeout')), \
             patch.object(release,'inspect',return_value=container('previous')):
            with self.assertRaisesRegex(
                    AssertionError,
                    'Candidata falhou.*health candidata.*rollback tambem falhou.*health anterior'):
                release._rollback_api(
                    pathlib.Path('/private/previous.json'),'previous',{},
                    AssertionError('health candidata timeout'))

if __name__=='__main__':unittest.main()
