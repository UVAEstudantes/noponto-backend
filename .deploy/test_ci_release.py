"""CI promotion exercises the existing frozen/manual executor without Docker or SSH."""
import copy
import json
import pathlib
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

from test_radar_release import release, base, running, IMAGE, PREVIOUS


class CiReleaseTests(unittest.TestCase):
    def execute(self, check=False, failure=None, drift=False, sequence='167', env_text=None, merged=None,
                marker='166', metadata_extra=None, frozen_env=None, migration_error=None):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            original = base()
            original['services']['api']['environment'].update(
                PhysicalEta__Enabled='true', HistoricalEtaShadow__Enabled='false', Radar__Enabled='true')
            if frozen_env:
                original['services']['api']['environment'].update(frozen_env)
            config = root / 'manual.json'
            config.write_text(json.dumps(original))
            metadata = {'configuration': str(config), 'image': PREVIOUS}
            if metadata_extra:
                metadata.update(metadata_extra)
            (root / 'active.manual.json').write_text(json.dumps(metadata))
            (root / 'active.run').write_text(marker + '\n')
            (root / 'deploy.lock').touch()
            before = running(original)
            # A newer manual image is intentionally adopted only when configuration matches.
            before['Image'] = 'sha256:' + 'd' * 64
            before['Config']['Image'] = 'noponto-api:manual-newer'
            if drift:
                before['Config']['Env'].append('PhysicalEta__Unexpected=true')
            candidate = copy.deepcopy(original)
            candidate['services']['api']['image'] = 'ghcr.io/guilhermedesales/noponto-api@' + IMAGE
            if merged:
                candidate['services']['api']['environment'].update(merged)
            after = running(candidate, IMAGE)
            env_file = root / 'server.env'
            if env_text is not None:
                env_file.write_text(env_text)
            args = types.SimpleNamespace(state=str(root), sequence=sequence, image=candidate['services']['api']['image'],
                                         commit='c' * 40, check=check)
            fcntl = types.SimpleNamespace(flock=lambda *a: None, LOCK_EX=1, LOCK_NB=2)
            signals = types.SimpleNamespace(SIGHUP=1, SIGINT=2, SIGTERM=15, signal=lambda *a: None)
            def command(command, *args):
                return IMAGE if command[:3] == ['docker', 'image', 'inspect'] else ''
            ordem = []
            def migrations(*a):
                ordem.append('migrations')
                if migration_error: raise migration_error
                return []
            def sobe(path):
                ordem.append('up')
            with (patch.object(release, 'radar_private'), patch.object(release, 'ENV_FILE', env_file),
                 patch.object(release, 'inspect', side_effect=[before, before, before] if failure else [before, after]),
                 patch.object(release, 'aplicar_migrations_deploy', side_effect=migrations) as aplicar,
                 patch.object(release, 'run', side_effect=command) as run,
                 patch.object(release, 'up', side_effect=sobe) as up,
                 patch.object(release, 'healthy', side_effect=[failure, None] if failure else None),
                 patch.dict(sys.modules, {'fcntl': fcntl, 'signal': signals})):
                error = None
                try:
                    release.ci_release(args)
                except BaseException as ex:
                    error = ex
            result = {p.name: p.read_bytes() for p in root.iterdir() if p.is_file()}
            self.ordem = ordem
            return original, metadata, before, result, run, up, error

    def test_preflight_is_readonly_and_checks_drift_and_sequence(self):
        for drift, sequence, denied in ((False, '167', False), (True, '167', True), (False, '166', True)):
            with self.subTest(drift=drift, sequence=sequence):
                _, _, _, files, run, up, error = self.execute(check=True, drift=drift, sequence=sequence)
                self.assertEqual(denied, error is not None)
                run.assert_not_called(); up.assert_not_called()
                self.assertEqual({'manual.json', 'active.manual.json', 'active.run', 'deploy.lock'}, set(files))
                self.assertEqual('166', files['active.run'].decode().strip())

    def test_rerun_same_release_reapplies_server_env(self):
        # Rerun mantem o run_id: mesma sequencia, commit e digest da release
        # ja aplicada reaplica o ambiente sem trocar a imagem.
        digest = 'ghcr.io/guilhermedesales/noponto-api@' + IMAGE
        merged = {'GpsSources__BusFallbackSource': 'ITS_CURRENT'}
        _, _, _, files, _, up, error = self.execute(
            marker='167', sequence='167',
            metadata_extra={'commit': 'c' * 40, 'digest': digest},
            env_text='GpsSources__BusFallbackSource=ITS_CURRENT\n', merged=merged)
        self.assertIsNone(error)
        candidate = json.loads(files['ci-active.json'])
        self.assertEqual('ITS_CURRENT',
                         candidate['services']['api']['environment']['GpsSources__BusFallbackSource'])
        self.assertEqual('167', files['active.run'].decode().strip())
        self.assertEqual(1, up.call_count)

    def test_equal_or_older_sequence_other_release_denied(self):
        digest = 'ghcr.io/guilhermedesales/noponto-api@' + IMAGE
        cases = (
            # Mesma sequencia, outro commit.
            dict(marker='167', sequence='167',
                 metadata_extra={'commit': 'd' * 40, 'digest': digest}),
            # Mesma sequencia e commit, outro digest.
            dict(marker='167', sequence='167',
                 metadata_extra={'commit': 'c' * 40, 'digest': digest + '0'}),
            # Sequencia menor mesmo sendo a mesma release.
            dict(marker='168', sequence='167',
                 metadata_extra={'commit': 'c' * 40, 'digest': digest}),
            # Mesma sequencia sem metadata de CI.
            dict(marker='167', sequence='167'),
        )
        for case in cases:
            with self.subTest(case=case):
                _, _, _, _, run, up, error = self.execute(**case)
                self.assertIsInstance(error, AssertionError)
                run.assert_not_called(); up.assert_not_called()

    def test_success_changes_only_api_image_and_persists_digest_sequence_and_live_rollback(self):
        original, _, before, files, run, up, error = self.execute()
        self.assertIsNone(error)
        candidate = json.loads(files['ci-active.json'])
        self.assertEqual('ghcr.io/guilhermedesales/noponto-api@' + IMAGE, candidate['services']['api']['image'])
        candidate['services']['api']['image'] = original['services']['api']['image']
        self.assertEqual(original, candidate)
        self.assertEqual(before['Image'], json.loads(files['ci-previous.json'])['services']['api']['image'])
        self.assertEqual(IMAGE, json.loads(files['active.manual.json'])['image'])
        self.assertEqual('167', files['active.run'].decode().strip())
        self.assertEqual(1, up.call_count)
        self.assertTrue(any(c.args[0][:2] == ['docker', 'pull'] for c in run.call_args_list))
        # Retencao de imagens roda depois do health confirmado.
        self.assertTrue(any(c.args[0][:2] == ['docker', 'images'] for c in run.call_args_list))

    def test_failed_health_or_interruption_restores_live_image_configuration_and_metadata(self):
        for failure in (RuntimeError('health'), KeyboardInterrupt()):
            with self.subTest(failure=type(failure).__name__):
                original, metadata, before, files, run, up, error = self.execute(failure=failure)
                self.assertIsInstance(error, type(failure))
                # Sem health, sem poda: rollback precisa das imagens intactas.
                self.assertFalse(any(c.args[0][:2] == ['docker', 'images']
                                     for c in run.call_args_list))
                restored = json.loads(files['ci-active.json'])
                self.assertEqual(before['Image'], restored['services']['api']['image'])
                restored['services']['api']['image'] = original['services']['api']['image']
                self.assertEqual(original, restored)
                self.assertEqual(metadata, json.loads(files['active.manual.json']))
                self.assertEqual('166', files['active.run'].decode().strip())
                self.assertEqual(['ci-active.json', 'ci-previous.json'], [c.args[0].name for c in up.call_args_list])

    def test_server_env_new_and_changed_apply_only_to_candidate(self):
        env_text = ('APPVERSAO__VERSAORECENTE=1.7.21-beta\n'
                    'UNRELATED=changed\n'
                    'POSTGRES_PORT=9999\nREDIS_PORT=6380\n'
                    'Radar__Enabled=false\nPhysicalEta__Enabled=false\n'
                    'ASPNETCORE_ENVIRONMENT=Development\n'
                    'NOVA_SEM_PREFIXO=ignored\nVAZIA__CHAVE=\n')
        merged = {'APPVERSAO__VERSAORECENTE': '1.7.21-beta', 'UNRELATED': 'changed'}
        original, _, _, files, _, up, error = self.execute(env_text=env_text, merged=merged)
        self.assertIsNone(error)
        candidate = json.loads(files['ci-active.json'])
        self.assertEqual('1.7.21-beta', candidate['services']['api']['environment']['APPVERSAO__VERSAORECENTE'])
        self.assertEqual('changed', candidate['services']['api']['environment']['UNRELATED'])
        self.assertEqual('Production', candidate['services']['api']['environment']['ASPNETCORE_ENVIRONMENT'])
        self.assertEqual('true', candidate['services']['api']['environment']['Radar__Enabled'])
        self.assertEqual('true', candidate['services']['api']['environment']['PhysicalEta__Enabled'])
        self.assertNotIn('POSTGRES_PORT', candidate['services']['api']['environment'])
        self.assertNotIn('NOVA_SEM_PREFIXO', candidate['services']['api']['environment'])
        self.assertNotIn('VAZIA__CHAVE', candidate['services']['api']['environment'])
        self.assertEqual(original['services']['redis'], candidate['services']['redis'])
        self.assertEqual(original['services']['api']['ports'], candidate['services']['api']['ports'])
        self.assertEqual(original['services']['api']['volumes'], candidate['services']['api']['volumes'])
        # Rollback guarda o ambiente anterior a mesclagem.
        self.assertEqual(original['services']['api']['environment'],
                         json.loads(files['ci-previous.json'])['services']['api']['environment'])
        self.assertEqual(1, up.call_count)

    def test_server_env_dollar_value_aborts_before_any_change(self):
        _, _, _, files, _, up, error = self.execute(env_text='APPVERSAO__VERSAORECENTE=1.7$21\n')
        self.assertIsInstance(error, AssertionError)
        up.assert_not_called()
        self.assertNotIn('ci-active.json', files)

    def test_check_with_server_env_writes_nothing(self):
        _, _, _, files, run, up, error = self.execute(
            check=True, env_text='APPVERSAO__VERSAORECENTE=1.7.21-beta\n')
        self.assertIsNone(error)
        run.assert_not_called(); up.assert_not_called()
        self.assertNotIn('ci-active.json', files)
        self.assertEqual('166', files['active.run'].decode().strip())

    def test_failed_health_rolls_back_merged_env_too(self):
        merged = {'APPVERSAO__VERSAORECENTE': '1.7.21-beta'}
        original, _, _, files, _, _, error = self.execute(
            failure=RuntimeError('health'),
            env_text='APPVERSAO__VERSAORECENTE=1.7.21-beta\n', merged=merged)
        self.assertIsInstance(error, RuntimeError)
        restored = json.loads(files['ci-active.json'])
        self.assertEqual(original['services']['api']['environment'],
                         restored['services']['api']['environment'])

    def test_discontinued_source_variable_purged_from_frozen_env(self):
        # Apagar a linha do .env nao removia a copia congelada; o deploy
        # remove a variavel da fonte descontinuada e ela nao volta pelo .env.
        frozen = {'GPS__API__BASE_URL': 'https://dados.mobilidade.rio/sppo/zirix/gps'}
        original, _, _, files, _, up, error = self.execute(
            frozen_env=frozen,
            env_text='GPS__API__BASE_URL=https://dados.mobilidade.rio/sppo/zirix/gps\n')
        self.assertIsNone(error)
        candidate = json.loads(files['ci-active.json'])
        self.assertNotIn('GPS__API__BASE_URL', candidate['services']['api']['environment'])
        # Rollback guarda o ambiente anterior inteiro, com a variavel.
        self.assertEqual(frozen['GPS__API__BASE_URL'],
                         json.loads(files['ci-previous.json'])['services']['api']
                         ['environment']['GPS__API__BASE_URL'])
        self.assertEqual(1, up.call_count)

    def test_parse_and_merge_rules(self):
        values = release.parse_dotenv(
            '# comentario\nexport A__B="valor com espaco" # nota\nA__B=ultimo\nC__D=simples # nota\n')
        self.assertEqual({'A__B': 'ultimo', 'C__D': 'simples'}, values)
        self.assertEqual({'APPVERSAO__VERSAORECENTE': 'nova'}, release.server_env_updates(
            {'appversao__versaorecente': 'nova'}, {'APPVERSAO__VERSAORECENTE': 'velha'}))
        self.assertEqual({}, release.server_env_updates(
            {'Radar__Push__BaseUrl': 'https://exp.host/'},
            {'Radar__Push__BaseUrl': 'https://exp.host/'}))


class RetencaoImagensTests(unittest.TestCase):
    """Poda pos-health com docker fake: atual + rollback ficam, resto sai."""

    ATUAL = 'sha256:' + 'b' * 64
    ROLLBACK = 'sha256:' + 'd' * 64
    ANTIGA = 'sha256:' + 'e' * 64
    EM_USO = 'sha256:' + 'f' * 64
    REPOS = {'ghcr.io/guilhermedesales/noponto-api', 'noponto-api'}

    def podar(self, manter, falha_rmi=False):
        linhas = [
            # Atual e rollback: tag e digest, nunca removidos.
            '%s\tghcr.io/guilhermedesales/noponto-api\t<none>\t%s' % (self.ATUAL, self.ATUAL),
            '%s\tnoponto-api\trollback-%s\t<none>' % (self.ROLLBACK, 'd' * 64),
            '%s\tghcr.io/guilhermedesales/noponto-api\t<none>\t%s' % (self.ROLLBACK, self.ROLLBACK),
            # Antiga com tag rollback e digest: os dois precisam sair.
            '%s\tnoponto-api\trollback-%s\t<none>' % (self.ANTIGA, 'e' * 64),
            '%s\tghcr.io/guilhermedesales/noponto-api\t<none>\t%s' % (self.ANTIGA, self.ANTIGA),
            # Antiga mas em uso por container parado: fica.
            '%s\tghcr.io/guilhermedesales/noponto-api\t<none>\t%s' % (self.EM_USO, self.EM_USO),
            # Outro servico: fora do escopo.
            'sha256:%s\tredis\t7\t<none>' % ('1' * 64),
        ]
        removidas = []
        def command(args, *resto):
            if args[:2] == ['docker', 'ps']:
                return 'container1\n'
            if args[:2] == ['docker', 'inspect']:
                return self.EM_USO + '\n'
            if args[:2] == ['docker', 'images']:
                return '\n'.join(linhas) + '\n'
            if args[:2] == ['docker', 'rmi']:
                if falha_rmi:
                    raise RuntimeError('em uso')
                removidas.append(args[2])
                return ''
            if args[:3] == ['docker', 'image', 'inspect']:
                raise RuntimeError('sumiu')
            raise AssertionError(args)
        with patch.object(release, 'run', side_effect=command):
            total = release._podar_imagens_antigas(manter, self.REPOS)
        return total, removidas

    def test_mantem_atual_rollback_e_em_uso_apaga_antiga_tag_e_digest(self):
        total, removidas = self.podar({self.ATUAL, self.ROLLBACK})
        self.assertEqual(1, total)
        self.assertEqual({'noponto-api:rollback-' + 'e' * 64,
                          'ghcr.io/guilhermedesales/noponto-api@' + self.ANTIGA},
                         set(removidas))

    def test_rerun_mesma_imagem_nao_poda_para_nao_apagar_rollback(self):
        total, removidas = self.podar({self.ATUAL})
        self.assertEqual((0, []), (total, removidas))

    def test_falha_na_poda_eh_fail_open(self):
        total, _ = self.podar({self.ATUAL, self.ROLLBACK}, falha_rmi=True)
        self.assertEqual(1, total)  # inspect confirma sumico; sem excecao


class DeployMigrationsTests(unittest.TestCase):
    """Backup e aplicacao com fakes de docker; nenhum banco real."""

    def aplicar(self, verificar, backup_error=False, aplicar_error=None, backups_antigos=0):
        import subprocess as sp
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            if backups_antigos:
                pasta = root / 'backups'; pasta.mkdir()
                for i in range(backups_antigos):
                    (pasta / ('pre-migration-2026010%d-000000-aaaaaaaaaaaa.dump' % i)).write_bytes(b'x')
            chamadas = []
            def command(cmd, *a):
                if cmd[:2] == ['docker', 'ps']:
                    return ''
                chamadas.append(cmd[-1])
                if cmd[-1] == 'verificar':
                    if isinstance(verificar, Exception): raise verificar
                    return verificar
                if aplicar_error: raise aplicar_error
                return 'APLICADA 20261221052839_AuditoriaAdminEstrutura\n'
            class DumpFake:
                # O backup roda via Popen com grupo proprio para o timeout
                # matar o pg_dump sem deixar orfao; o fake escreve no
                # destino e sai com o codigo combinado.
                pid = 424242
                def __init__(self, cmd, stdout=None, **kw):
                    chamadas.append('backup')
                    self.codigo = 1 if backup_error else 0
                    if not backup_error:
                        stdout.write(b'PGDMP-fixture')
                def wait(self, timeout=None):
                    return self.codigo
            with (patch.object(release, 'STATE', root),
                 patch.object(release, 'run', side_effect=command),
                 patch.object(release, '_run_streaming',
                              side_effect=lambda cmd, *a: command(cmd)),
                 patch.dict(release.os.environ,
                            {'NOPONTO_DEPLOY_BACKUP_DIR': str(root / 'backups')}),
                 patch.object(release.subprocess, 'Popen', DumpFake)):
                error = None
                try:
                    pendentes = release.aplicar_migrations_deploy(
                        'ghcr.io/guilhermedesales/noponto-api@' + IMAGE,
                        {'ASPNETCORE_ENVIRONMENT': 'Production'}, 'c' * 40)
                except BaseException as ex:
                    error, pendentes = ex, None
            arquivos = sorted(p.name for p in root.rglob('*') if p.is_file())
            return pendentes, error, chamadas, arquivos

    def test_sem_pendente_eh_noop_sem_backup(self):
        pendentes, error, chamadas, arquivos = self.aplicar('PENDENTES 0\n')
        self.assertIsNone(error)
        self.assertEqual([], pendentes)
        self.assertEqual(['verificar'], chamadas)
        self.assertEqual([], arquivos)

    def test_pendente_faz_backup_antes_de_aplicar_e_rotaciona(self):
        pendentes, error, chamadas, arquivos = self.aplicar(
            'PENDENTES 1\nPENDENTE 20261221052839_AuditoriaAdminEstrutura\n',
            backups_antigos=4)
        self.assertIsNone(error)
        self.assertEqual(['20261221052839_AuditoriaAdminEstrutura'], pendentes)
        self.assertEqual(['verificar', 'backup', 'aplicar'], chamadas)
        dumps = [a for a in arquivos if a.endswith('.dump')]
        self.assertEqual(3, len(dumps))
        self.assertNotIn('migration.env', arquivos)

    def test_falha_de_backup_aborta_sem_aplicar(self):
        _, error, chamadas, arquivos = self.aplicar(
            'PENDENTES 1\nPENDENTE 20261221052839_AuditoriaAdminEstrutura\n',
            backup_error=True)
        self.assertIsInstance(error, AssertionError)
        self.assertIn('Backup pre-migration falhou', str(error))
        self.assertEqual(['verificar', 'backup'], chamadas)
        self.assertEqual([], [a for a in arquivos if a.endswith('.dump')])

    def test_falha_ao_aplicar_aborta(self):
        import subprocess as sp
        falha = sp.CalledProcessError(1, 'docker', output='Falha nas migrations do deploy: NpgsqlException\n')
        _, error, chamadas, _ = self.aplicar(
            'PENDENTES 1\nPENDENTE 20261221052839_AuditoriaAdminEstrutura\n',
            aplicar_error=falha)
        self.assertIsInstance(error, RuntimeError)
        self.assertEqual(['verificar', 'backup', 'aplicar'], chamadas)

    def test_destrutiva_sem_liberacao_aborta(self):
        import subprocess as sp
        falha = sp.CalledProcessError(
            2, 'docker',
            output='Migration destrutiva sem liberacao: 20260101000000_RemoveLegado. '
                   'Libere em migrations-liberadas.txt com o id e o motivo, ou aplique manualmente.\n')
        _, error, chamadas, _ = self.aplicar(
            'PENDENTES 1\nPENDENTE 20260101000000_RemoveLegado\n',
            aplicar_error=falha)
        self.assertIsInstance(error, RuntimeError)
        self.assertIn('destrutiva sem liberacao', str(error))
        self.assertEqual(['verificar', 'backup', 'aplicar'], chamadas)

    def test_timeout_no_verificar_remove_orfao_e_tenta_de_novo(self):
        import subprocess as sp
        chamadas = []
        def command(cmd, *a):
            chamadas.append(cmd)
            if cmd[:3] == ['docker', 'rm', '-f']:
                return ''
            if len([c for c in chamadas if c[-1] == 'verificar']) == 1:
                raise sp.TimeoutExpired(cmd, 240)
            return 'PENDENTES 0\n'
        with (patch.object(release, 'run', side_effect=command),
              patch.object(release, '_run_streaming',
                           side_effect=lambda cmd, *a: command(cmd))):
            output = release._migration_command('img', 'env', 'verificar', 240)
        self.assertEqual('PENDENTES 0\n', output)
        # Container nomeado nas duas tentativas e orfao removido pelo nome.
        nomes = [c[c.index('--name') + 1] for c in chamadas if '--name' in c]
        self.assertEqual(2, len(nomes))
        self.assertNotEqual(nomes[0], nomes[1])
        self.assertIn(['docker', 'rm', '-f', nomes[0]], chamadas)

    def test_timeout_persistente_nomeia_modo_e_aplicar_nao_repete(self):
        import subprocess as sp
        for mode, tentativas in (('verificar', 2), ('aplicar', 1)):
            chamadas = []
            def command(cmd, *a):
                chamadas.append(cmd)
                if cmd[:3] == ['docker', 'rm', '-f']:
                    return ''
                raise sp.TimeoutExpired(cmd, 240)
            with (patch.object(release, 'run', side_effect=command),
                  patch.object(release, '_run_streaming',
                               side_effect=lambda cmd, *a: command(cmd))):
                with self.assertRaises(RuntimeError) as raised:
                    release._migration_command('img', 'env', mode, 240)
            self.assertIn(mode, str(raised.exception))
            self.assertIn('240 s', str(raised.exception))
            self.assertIn('API antiga intacta', str(raised.exception))
            self.assertEqual(tentativas,
                             len([c for c in chamadas if c[-1] == mode]))
            self.assertEqual(tentativas,
                             len([c for c in chamadas
                                  if c[:3] == ['docker', 'rm', '-f']]))


    def test_verificar_sql_sem_container_candidato(self):
        chamadas = []
        def command(cmd, *a):
            chamadas.append(cmd)
            sql = cmd[-1]
            if 'to_regclass' in sql:
                return 't\n'
            return '20260101000000_Uma\n20260102000000_Duas\n'
        with patch.object(release, 'run', side_effect=command):
            pendentes = release._verificar_pendentes_sql(
                ['20260101000000_Uma', '20260103000000_Tres'])
        self.assertEqual(['20260103000000_Tres'], pendentes)
        self.assertTrue(all(c[:2] == ['docker', 'exec'] for c in chamadas))
        self.assertTrue(all('transporte_postgres' in c for c in chamadas))

    def test_verificar_sql_sem_historico_tudo_pendente(self):
        with patch.object(release, 'run', return_value='f\n'):
            pendentes = release._verificar_pendentes_sql(
                ['20260101000000_Uma'])
        self.assertEqual(['20260101000000_Uma'], pendentes)

    def test_limpar_orfaos_remove_sem_nome_e_preserva_api(self):
        removidos = []
        def command(cmd, *a):
            if cmd[:2] == ['docker', 'ps']:
                return 'aaa111\nbbb222\nccc333\n'
            if cmd[:2] == ['docker', 'inspect']:
                return ('aaa111 /noponto_api ["dotnet","NoPonto.dll"] null\n'
                        'bbb222 /quirky_name ["--deploy-migrations","verificar"] '
                        '["dotnet","NoPonto.dll"]\n'
                        'ccc333 /noponto-deploy-migrations-abc123 '
                        '["--deploy-migrations","aplicar"] null\n')
            if cmd[:3] == ['docker', 'rm', '-f']:
                removidos.append(cmd[3])
                return ''
            raise AssertionError(cmd)
        with patch.object(release, 'run', side_effect=command):
            nomes = release._limpar_orfaos_migrations()
        self.assertEqual(['bbb222', 'ccc333'], removidos)
        self.assertEqual(['quirky_name', 'noponto-deploy-migrations-abc123'],
                         nomes)

    def test_streaming_entrega_saida_e_timeout_mata_cliente(self):
        import subprocess as sp
        import sys as _sys
        saida = release._run_streaming(
            [_sys.executable, '-c', "print('PENDENTES 0', flush=True)"],
            10, 'teste')
        self.assertEqual('PENDENTES 0\n', saida)
        with self.assertRaises(sp.TimeoutExpired):
            release._run_streaming(
                [_sys.executable, '-c',
                 "import time; print('conectando', flush=True); time.sleep(30)"],
                1, 'teste')

    def test_migration_antes_da_troca_e_falha_nao_troca_api(self):
        ci = CiReleaseTests('test_success_changes_only_api_image_and_persists_digest_sequence_and_live_rollback')
        _, _, _, files, _, up, error = ci.execute()
        self.assertIsNone(error)
        self.assertEqual(['migrations', 'up'], ci.ordem)
        _, metadata, _, files, _, up, error = ci.execute(
            migration_error=RuntimeError('backup falhou'))
        self.assertIsInstance(error, RuntimeError)
        up.assert_not_called()
        self.assertNotIn('ci-active.json', files)
        self.assertEqual(metadata, json.loads(files['active.manual.json']))
        self.assertEqual('166', files['active.run'].decode().strip())

class RadarPrivateTests(unittest.TestCase):
    def test_permissao_aberta_nomeia_caminho_e_modo(self):
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / 'ci-active.json'
            path.write_text('{}'); path.chmod(0o644)
            with self.assertRaises(AssertionError) as raised:
                release.radar_private(path)
            self.assertIn('ci-active.json', str(raised.exception))
            self.assertIn('644', str(raised.exception))
            path.chmod(0o600)
            release.radar_private(path)


class DeployLockTests(unittest.TestCase):
    def test_lock_ocupado_nomeia_caminho_e_pid(self):
        # Deploy interrompido pelo timeout do CI pode deixar processo remoto
        # segurando o lock; o proximo precisa dizer que e lock e de quem e,
        # em vez de BlockingIOError seco.
        import fcntl
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / 'deploy.lock'
            with path.open('a+') as holder:
                fcntl.flock(holder, fcntl.LOCK_EX | fcntl.LOCK_NB)
                holder.write('4242\n'); holder.flush()
                with self.assertRaises(AssertionError) as raised:
                    with release.deploy_lock(path):
                        pass
            message = str(raised.exception)
            self.assertIn('lock ocupado', message)
            self.assertIn(str(path), message)
            self.assertIn('4242', message)

    def test_lock_livre_grava_pid(self):
        with tempfile.TemporaryDirectory() as directory:
            path = pathlib.Path(directory) / 'deploy.lock'
            with release.deploy_lock(path):
                self.assertTrue(path.read_text().strip().isdigit())
