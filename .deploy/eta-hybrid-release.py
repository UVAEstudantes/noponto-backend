#!/usr/bin/env python3
"""API-only SSH release preserving the already published manual production base.

Run on the server from a private release directory containing NoPonto.dll/pdb.
No rendered Compose/env/credentials are printed. Rollback toggles the flag on the
same image; failed activation restores the frozen pre-release configuration.
"""
import argparse, contextlib, copy, hashlib, json, os, pathlib, re, select, shutil, stat, subprocess, time, uuid

ROOT = pathlib.Path(__file__).resolve().parent
STATE = pathlib.Path('/home/guilherme/.noponto-deploy')
BASE = STATE / 'network-27/promoted.json'
ENV_FILE = pathlib.Path('/opt/stacks/noponto/.env')

def log(message):
    # Saida imediata: sem flush, o log do CI fica mudo ate o fim do processo
    # e um passo lento parece travamento sem pista nenhuma.
    print(message, flush=True)

@contextlib.contextmanager
def deploy_lock(path, check=False):
    """Lock exclusivo nao bloqueante do deploy, com dono nomeado.

    Um deploy interrompido pelo timeout do CI pode deixar o processo remoto
    vivo segurando o lock; o proximo deploy batia em BlockingIOError seco,
    sem dizer que era lock nem quem segurava. O pid gravado no arquivo
    permite conferir o processo no servidor antes de reexecutar.
    """
    import fcntl
    with path.open('r+' if check else 'a+') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            lock.seek(0)
            holder = lock.read().strip()
            detail = ' pid ' + holder if holder.isdigit() else ''
            raise AssertionError(
                'Deploy ja em andamento: lock ocupado em %s%s. '
                'Confira o processo no servidor antes de reexecutar.' % (path, detail)) from None
        if not check:
            lock.seek(0); lock.truncate(); lock.write(str(os.getpid()) + '\n'); lock.flush()
        yield


def run(args, timeout=120):
    return subprocess.check_output(args, stderr=subprocess.STDOUT, timeout=timeout, text=True)

def _run_streaming(args, timeout, rotulo):
    # check_output segura a saida ate o fim: um container lento parecia
    # travado sem dizer a etapa. Aqui cada linha vai ao log na hora e um
    # sinal de vida sai a cada 30 s; a saida completa volta para o chamador
    # analisar (so ids de migration e status, sem segredo).
    processo = subprocess.Popen(args, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, text=True, bufsize=1)
    linhas = []
    inicio = time.monotonic()
    ultimo_sinal = inicio
    try:
        while True:
            if processo.poll() is not None:
                resto = processo.stdout.read() if processo.stdout else ''
                if resto:
                    linhas.append(resto)
                    for linha in resto.splitlines():
                        if linha.strip():
                            log(linha.rstrip())
                break
            prontos, _, _ = select.select([processo.stdout], [], [], 1)
            if prontos:
                linha = processo.stdout.readline()
                if linha:
                    linhas.append(linha)
                    if linha.strip():
                        log(linha.rstrip())
                    ultimo_sinal = time.monotonic()
            agora = time.monotonic()
            if agora - inicio >= timeout:
                raise subprocess.TimeoutExpired(args, timeout,
                                                output=''.join(linhas))
            if agora - ultimo_sinal >= 30:
                log('%s: aguardando ha %d s.' % (rotulo, int(agora - inicio)))
                ultimo_sinal = agora
    except BaseException:
        if processo.poll() is None:
            processo.kill()
            processo.wait()
        raise
    finally:
        if processo.stdout:
            processo.stdout.close()
    if processo.returncode != 0:
        raise subprocess.CalledProcessError(processo.returncode, args,
                                            output=''.join(linhas))
    return ''.join(linhas)

def inspect():
    return json.loads(run(['docker', 'inspect', 'noponto_api'], 15))[0]

def _podar_imagens_antigas(manter, repositorios):
    """Retencao pos-health: atual + 1 rollback, resto das imagens do servico sai.

    Cada deploy baixava uma imagem nova e criava uma tag rollback-*, sem
    nunca apagar as anteriores: em 2026-12-29 eram ~27 rollbacks da API
    ocupando ~5 GB do SSD de 109 GB. A poda roda so depois do health e do
    estado gravados, mantem as imagens em `manter` e qualquer imagem em uso
    por container (rodando ou parado), e apaga tags e digests antigos dos
    repositorios do servico. Fail-open: erro aqui vira aviso no log, nunca
    derruba um deploy ja confirmado. Com menos de duas imagens para manter
    (rerun da mesma release, em que atual e anterior sao a mesma) nao poda:
    sem isso o rerun apagaria o rollback de verdade.
    """
    manter = {imagem for imagem in manter if imagem}
    if len(manter) < 2:
        return 0
    try:
        containers = run(['docker', 'ps', '-aq'], 30).split()
        if containers:
            manter.update(run(['docker', 'inspect', '--format', '{{.Image}}']
                              + containers, 30).split())
        referencias = {}
        for linha in run(['docker', 'images', '--digests', '--no-trunc',
                          '--format', '{{.ID}}\t{{.Repository}}\t{{.Tag}}\t{{.Digest}}'],
                         60).splitlines():
            partes = linha.split('\t')
            if len(partes) != 4:
                continue
            imagem_id, repositorio, tag, digest = partes
            if repositorio not in repositorios:
                continue
            if digest.startswith('sha256:'):
                referencia = repositorio + '@' + digest
            elif tag != '<none>':
                referencia = repositorio + ':' + tag
            else:
                continue
            referencias.setdefault(imagem_id, set()).add(referencia)
        removidas = falhas = 0
        for imagem_id, refs in referencias.items():
            if imagem_id in manter:
                continue
            # Apagar por referencia: a mesma imagem tem tag rollback-* e
            # digest do registry; remover so um dos dois nao libera os bytes.
            for referencia in sorted(refs):
                try:
                    run(['docker', 'rmi', referencia], 120)
                except Exception:
                    falhas += 1
            try:
                run(['docker', 'image', 'inspect', '--format', '{{.Id}}', imagem_id], 30)
            except Exception:
                removidas += 1
            else:
                # Sobrou referencia fora dos repositorios do servico ou uso
                # nao listado: tenta pelo id e aceita a recusa do Docker.
                try:
                    run(['docker', 'rmi', imagem_id], 120)
                    removidas += 1
                except Exception:
                    falhas += 1
        if removidas or falhas:
            log('Retencao de imagens: %d antiga(s) removida(s), %d falha(s) '
                'ignorada(s); mantidas atual e rollback.' % (removidas, falhas))
        return removidas
    except Exception as erro:
        log('Retencao de imagens nao rodou (%s); deploy confirmado nao e '
            'afetado.' % type(erro).__name__)
        return 0

def save(name, value):
    path = ROOT / name
    path.write_text(json.dumps(value)); path.chmod(0o600)
    return path

def _sanitizar_diagnostico(texto, maximo_linhas=60):
    # Log do candidato e indispensavel para distinguir startup lento de
    # crash, mas nunca pode vazar segredo para o CI. Redige valores de
    # chaves sensiveis e query strings, limita linhas/tamanho e mantem a
    # etapa final do startup, que e onde a causa costuma estar.
    linhas = []
    for linha in (texto or '').splitlines()[-maximo_linhas:]:
        linha = re.sub(
            r'(?i)\b(password|passwd|pwd|token|secret|api[-_ ]?key|'
            r'authorization|connectionstring|connection string)\b'
            r'(\s*[:=]\s*|\s+)([^\s,;]+)',
            r'\1\2[redigido]', linha)
        linha = re.sub(r'(https?://[^\s?]+)\?[^\s]*', r'\1?[redigido]', linha)
        linhas.append(linha[:500])
    return '\n'.join(linhas)[-12000:]

def _log_container(rotulo, linhas=60):
    try:
        saida = run(['docker', 'logs', '--tail', str(linhas),
                     '--timestamps', 'noponto_api'], 20)
    except Exception as error:
        log('Diagnostico %s: nao foi possivel ler logs do container (%s).'
            % (rotulo, type(error).__name__))
        return ''
    limpo = _sanitizar_diagnostico(saida, linhas)
    if limpo:
        log('Ultimas linhas do container (%s):\n%s' % (rotulo, limpo))
    else:
        log('Diagnostico %s: container sem logs.' % rotulo)
    return saida

def _pressao_io():
    try:
        texto = pathlib.Path('/proc/pressure/io').read_text()
        match = re.search(r'^some .*avg60=([0-9.]+)', texto, re.M)
        return float(match.group(1)) if match else None
    except Exception:
        return None

def up(path):
    try:
        run(['docker', 'compose', '-p', 'noponto', '--project-directory', '/opt/stacks/noponto',
             '--env-file', '/dev/null', '-f', str(path), 'up', '-d', '--no-deps', '--no-build', '--pull', 'never', 'api'], 300)
    except subprocess.TimeoutExpired:
        _log_container('troca da API')
        raise AssertionError(
            'Troca da API estourou 300 s no docker compose up; '
            'rollback sera tentado.') from None
    except subprocess.CalledProcessError as error:
        detalhe = _sanitizar_diagnostico(error.output or '', 20)
        _log_container('troca da API')
        raise AssertionError(
            'Troca da API falhou no docker compose up (codigo %s)%s; '
            'rollback sera tentado.' % (
                error.returncode,
                ': ' + detalhe.splitlines()[-1] if detalhe else '')) from None

def healthy(image, rotulo='API candidata', timeout_base=None,
            timeout_maximo=None):
    # O health antigo fazia 60 voltas fixas e inspect() fora do try:
    # durante a recriacao, container ausente/lento gerava
    # CalledProcessError imediato, rollback e nenhum log do candidato
    # (runs 480/482, com I/O saturado). Startup bloqueia antes do
    # app.Run (schema/Redis), entao sob pressao de I/O ele pode passar
    # de 2 min sem estar quebrado.
    #
    # Prazo adaptativo sem mascarar falha: base de 240 s; so estende
    # ate 420 s se o container exato estiver vivo, sem restart/OOM, e
    # houver progresso de log ou pressao de I/O alta. Crash, OOM,
    # restart, imagem errada persistente e silencio sem pressao falham
    # nomeados, com estado/HTTP/logs sanitizados antes do rollback.
    if timeout_base is None:
        try:
            timeout_base = int(os.environ.get('NOPONTO_HEALTH_TIMEOUT', '240'))
        except ValueError:
            timeout_base = 240
    timeout_base = max(30, min(timeout_base, 360))
    if timeout_maximo is None:
        timeout_maximo = min(480, timeout_base + 180)
    timeout_maximo = max(timeout_base, min(timeout_maximo, 600))

    inicio = time.monotonic()
    prazo = inicio + timeout_base
    estendeu = False
    good = 0
    # Progresso precisa ser mudanca observada, nao a mera existencia de
    # log antigo: foto inicial da cauda e relogio de progresso vencido.
    ultimo_log_progresso = inicio - 91
    ultimo_sinal = inicio
    try:
        assinatura_log = hashlib.sha256(run(
            ['docker', 'logs', '--tail', '5', '--timestamps',
             'noponto_api'], 15).encode()).hexdigest()
    except Exception:
        assinatura_log = None
    ultimo_estado = 'container ainda nao inspecionado'
    ultimo_http = 'sem resposta'
    imagem_errada_desde = None
    morto_desde = None

    def falhar(motivo):
        decorrido = int(time.monotonic() - inicio)
        _log_container(rotulo)
        raise AssertionError(
            'Health %s falhou apos %d s: %s. Estado: %s. HTTP: %s. '
            'Pressao de I/O avg60: %s.' % (
                rotulo, decorrido, motivo, ultimo_estado, ultimo_http,
                ('%.1f%%' % _pressao_io()) if _pressao_io() is not None
                else 'indisponivel'))

    while True:
        agora = time.monotonic()
        container = None
        try:
            container = inspect()
        except Exception as error:
            # Ausencia transitoria e esperada enquanto o Compose recria.
            ultimo_estado = 'inspect indisponivel (%s)' % type(error).__name__
            good = 0
        if container is not None:
            estado = container.get('State') or {}
            restart = container.get('RestartCount', 0)
            ultimo_estado = (
                'status=%s running=%s restart=%s oom=%s exit=%s imagem=%s'
                % (estado.get('Status'), estado.get('Running'), restart,
                   estado.get('OOMKilled'), estado.get('ExitCode'),
                   'esperada' if container.get('Image') == image else 'outra'))
            if container.get('Image') != image:
                imagem_errada_desde = imagem_errada_desde or agora
                good = 0
                if agora - imagem_errada_desde >= 30:
                    falhar('container seguiu em outra imagem por 30 s')
            else:
                imagem_errada_desde = None
                if estado.get('OOMKilled') or restart:
                    falhar('container sofreu OOM ou reiniciou')
                if not estado.get('Running'):
                    morto_desde = morto_desde or agora
                    good = 0
                    # Created/restarting pode ser so a recriacao; exited/
                    # dead persistente e crash, nao espera maior.
                    if (estado.get('Status') in ('exited', 'dead')
                            and agora - morto_desde >= 6):
                        falhar('container parou durante o startup')
                else:
                    morto_desde = None
                    try:
                        code = run(['curl', '-sS', '-o', '/dev/null', '-w',
                                    '%{http_code}', '--connect-timeout', '2',
                                    '--max-time', '5',
                                    'http://127.0.0.1:8080/health/live'], 8).strip()
                        ultimo_http = code or 'sem codigo'
                        good = good + 1 if code == '200' else 0
                    except Exception as error:
                        ultimo_http = 'erro %s' % type(error).__name__
                        good = 0
                    if good >= 3:
                        log('Health %s confirmado em %d s.'
                            % (rotulo, int(time.monotonic() - inicio)))
                        return

        agora = time.monotonic()
        if agora - ultimo_sinal >= 30:
            # Progresso e a cauda do log mudar; nao imprime o log inteiro
            # a cada sinal, so estado resumido para o CI nao ficar mudo.
            try:
                cauda = run(['docker', 'logs', '--tail', '5',
                             '--timestamps', 'noponto_api'], 15)
                assinatura = hashlib.sha256(cauda.encode()).hexdigest()
                if assinatura != assinatura_log:
                    ultimo_log_progresso = agora
                assinatura_log = assinatura
            except Exception:
                pass
            pressao = _pressao_io()
            log('Health %s aguardando ha %d s: %s; HTTP %s; I/O avg60 %s.'
                % (rotulo, int(agora - inicio), ultimo_estado, ultimo_http,
                   ('%.1f%%' % pressao) if pressao is not None else 'n/d'))
            ultimo_sinal = agora

        if agora >= prazo:
            vivo = bool(container and container.get('Image') == image
                        and (container.get('State') or {}).get('Running')
                        and not (container.get('State') or {}).get('OOMKilled')
                        and not container.get('RestartCount', 0))
            pressao = _pressao_io()
            progredindo = agora - ultimo_log_progresso <= 90
            if (not estendeu and vivo and timeout_maximo > timeout_base
                    and ((pressao is not None and pressao >= 40)
                         or progredindo)):
                estendeu = True
                prazo = inicio + timeout_maximo
                log('Health %s: prazo estendido de %d s para %d s '
                    '(container vivo, %s).' % (
                        rotulo, timeout_base, timeout_maximo,
                        ('pressao de I/O %.1f%%' % pressao)
                        if pressao is not None and pressao >= 40
                        else 'logs progredindo'))
            else:
                falhar('timeout de startup sem health confirmado')
        time.sleep(2)

def _rollback_api(restored, before_image, original, candidate_error):
    """Rollback nomeado: falha dele nao apaga a causa da candidata."""
    try:
        up(restored)
        healthy(before_image, 'API anterior (rollback)',
                timeout_base=180, timeout_maximo=300)
        radar_assert_running(original, inspect())
    except BaseException as rollback_error:
        raise AssertionError(
            'Candidata falhou (%s: %s) e rollback tambem falhou '
            '(%s: %s); conferir container noponto_api no servidor.' % (
                type(candidate_error).__name__, candidate_error,
                type(rollback_error).__name__, rollback_error)) from None

# Radar extends the existing frozen/API-only release path, using the same lock,
# health checks and no-build/no-pull up(). Existing ETA modes remain unchanged.
RADAR_FLAGS = ('Radar__Enabled', 'Radar__WorkerEnabled', 'Radar__PushEnabled',
               'Radar__Push__ControlledTestsEnabled', 'Radar__Push__ExperimentalEnabled',
               'Radar__Push__PublicEnabled', 'Radar__Push__ExternalTransportEnabled')
RADAR_LIMITS = {
    'MaxLinhas': (1, 50), 'MaxContextos': (1, 50), 'MaxRegistrosPorDia': (1, 5000),
    'MaxSessoesAtivas': (1, 10000), 'IntervalSeconds': (10, 300), 'MaxParadasPorCiclo': (1, 100),
    'MaxSessoesPorCiclo': (1, 2000), 'MaxSessoesPorParada': (1, 1000),
    'MaxContextosPorParada': (1, 200), 'MaxEventosPorParada': (1, 2000),
    'MaxConcorrencia': (1, 4), 'QueryTimeoutSeconds': (1, 30), 'CandidateTtlSeconds': (1, 120),
    'JanelaValidadeOcorrenciaMinutos': (1, 55),
    'Push__MaxRequestsPerMinute': (1, 600), 'Push__MaxPendingReceipts': (1, 1024),
    'Push__MaxAttempts': (1, 3), 'Push__MaxConcurrency': (1, 2), 'Push__MinIntervalSeconds': (1, 300)}
RADAR_FILES = ('/run/secrets/radar-push-encryption.key', '/run/secrets/radar-expo-access-token')

def radar_candidate(base, overlay, image=None):
    """Only Radar environment and two readonly secret mounts can change."""
    assert set(overlay) == {'services'} and set(overlay['services']) == {'api'}
    changes = overlay['services']['api']
    assert set(changes) <= {'environment', 'volumes'}
    candidate = copy.deepcopy(base); api = candidate['services']['api']
    env = api.setdefault('environment', {})
    assert env.get('ASPNETCORE_ENVIRONMENT') == 'Production'
    assert env.get('DOTNET_ENVIRONMENT', 'Production') == 'Production'
    assert not api.get('build') and not api.get('command') and not api.get('entrypoint')
    # Reject configuration aliases, never silently normalize conflicting flags.
    for key in env:
        if key.replace(':', '__').lower().startswith('radar__'):
            assert key.startswith('Radar__') and ':' not in key
    allowed = set(RADAR_FLAGS) | {'Radar__' + k for k in RADAR_LIMITS} | {
        'Radar__Push__ProjectId', 'Radar__Push__EncryptionKeyFile', 'Radar__Push__ExpoAccessTokenFile'}
    for key in env:
        if key.startswith('Radar__'):
            assert key in allowed or key == 'Radar__Push__BaseUrl' or re.fullmatch(r'Radar__Push__AllowedInstallationIds__(?:[0-9]|[1-9][0-9])', key)
    for key, value in changes.get('environment', {}).items():
        assert key in allowed and isinstance(value, str)
        if key in RADAR_FLAGS: assert value in ('true', 'false')
        if key.startswith('Radar__') and key[7:] in RADAR_LIMITS:
            low, high = RADAR_LIMITS[key[7:]]; assert low <= int(value) <= high
        env[key] = value
    for volume in changes.get('volumes', []):
        assert set(volume) == {'type', 'source', 'target', 'read_only', 'bind'}
        assert volume['type'] == 'bind' and volume['read_only'] is True
        assert volume['bind'] == {'create_host_path': False}
        assert volume['target'] in RADAR_FILES and pathlib.PurePosixPath(volume['source']).is_absolute()
        api['volumes'] = [v for v in api.get('volumes', []) if v['target'] != volume['target']] + [copy.deepcopy(volume)]
    assert int(env.get('Radar__MaxContextos', 40)) >= int(env.get('Radar__MaxLinhas', 20))
    assert env.get('Radar__Push__ControlledTestsEnabled', 'false') == 'false'
    assert env.get('Radar__Push__ExperimentalEnabled', 'false') == 'false'
    if env.get('Radar__Push__PublicEnabled', 'false') == 'true':
        assert all(env.get(k) == 'true' for k in RADAR_FLAGS if k not in
                   ('Radar__Push__ControlledTestsEnabled', 'Radar__Push__ExperimentalEnabled'))
        assert uuid.UUID(env['Radar__Push__ProjectId']).int != 0
        assert env.get('Radar__Push__EncryptionKeyFile') == RADAR_FILES[0]
        for option, target in [('EncryptionKeyFile', RADAR_FILES[0]), ('ExpoAccessTokenFile', RADAR_FILES[1])]:
            path = env.get('Radar__Push__' + option, '')
            if path:
                assert path == target
                mounts = [v for v in api.get('volumes', []) if v['target'] == target]
                assert len(mounts) == 1 and mounts[0]['type'] == 'bind' and mounts[0].get('read_only') is True
    else:
        assert all(env.get(k, 'false') == 'false' for k in RADAR_FLAGS)
    if image:
        assert re.fullmatch(r'(?:sha256:[a-f0-9]{64}|ghcr.io/guilhermedesales/noponto-api@sha256:[a-f0-9]{64})', image)
        api['image'] = image
    return candidate

def radar_assert_running(base, running):
    api = base['services']['api']; actual = dict(x.split('=', 1) for x in running['Config']['Env'])
    assert api['image'] in (running['Config']['Image'], running['Image'])
    assert running['Config']['Labels']['com.docker.compose.project'] == 'noponto'
    assert running['Config']['Labels']['com.docker.compose.service'] == 'api'
    assert all(actual.get(k) == str(v) for k, v in api.get('environment', {}).items())
    select = lambda env: {k: v for k, v in env.items() if k.replace(':', '__').lower().startswith('radar__')}
    assert select(actual) == select(api.get('environment', {}))
    expected = {v['target']: (v['type'], v['source'], not v.get('read_only', False)) for v in api.get('volumes', [])}
    mounted = {v['Destination']: (v['Type'], v.get('Source', ''), v['RW']) for v in running['Mounts']}
    assert expected == mounted
    ports = {(str(p['target']) + '/' + p.get('protocol', 'tcp'), str(p['published']), p.get('host_ip') or '0.0.0.0')
             for p in api.get('ports', [])}
    actual_ports = {(target, p['HostPort'], p.get('HostIp') or '0.0.0.0')
                    for target, bindings in (running['HostConfig'].get('PortBindings') or {}).items() for p in bindings or []}
    assert ports == actual_ports
    assert running['State']['Running'] and not running['State']['OOMKilled']

def radar_private(path, directory=False):
    # Mensagens nomeiam caminho e permissao, nunca conteudo: arquivo de
    # estado editado a mao costuma voltar com permissao padrao (644) e o
    # deploy recusava com AssertionError seco, sem dizer onde.
    assert path.is_absolute() and not path.is_symlink(), \
        'Caminho de estado invalido (absoluto e sem symlink): ' + str(path)
    info = path.stat()
    assert info.st_uid == os.geteuid(), \
        'Arquivo de estado de outro dono: ' + str(path)
    assert stat.S_IMODE(info.st_mode) & 0o077 == 0, \
        'Arquivo de estado sem permissao privada (esperado 600, atual %03o): %s' % (
            stat.S_IMODE(info.st_mode), path)
    assert path.is_dir() if directory else path.is_file(), \
        'Arquivo de estado com tipo inesperado: ' + str(path)

def radar_save(name, value):
    path = ROOT / name; temporary = path.with_suffix('.tmp')
    temporary.write_text(json.dumps(value)); temporary.chmod(0o600); temporary.replace(path)
    return path

def radar_release(args):
    os.umask(0o077); radar_private(ROOT, directory=True)
    assert args.config
    config = pathlib.Path(args.config); radar_private(config)
    with deploy_lock(STATE / 'deploy.lock'):
        base = json.loads(config.read_text()); before = inspect(); radar_assert_running(base, before)
        original = copy.deepcopy(base); original['services']['api']['image'] = before['Image']
        if args.mode == 'radar-restore':
            result = json.loads((ROOT / 'radar-result.json').read_text())
            assert before['Image'] == result['image']
            candidate = json.loads((ROOT / 'radar-previous.json').read_text())
        elif args.mode == 'radar-disable':
            candidate = radar_candidate(base, {'services': {'api': {'environment': {k: 'false' for k in RADAR_FLAGS}}}})
        else:
            assert args.radar_overlay
            overlay = pathlib.Path(args.radar_overlay); radar_private(overlay)
            candidate = radar_candidate(base, json.loads(overlay.read_text()), args.image)
        # Metadata only: never read the actual encryption/access-token secret here.
        for volume in candidate['services']['api'].get('volumes', []):
            if volume['target'] in RADAR_FILES: radar_private(pathlib.Path(volume['source']))
        image = candidate['services']['api']['image']
        image_id = run(['docker', 'image', 'inspect', '--format', '{{.Id}}', image]).strip()
        assert re.fullmatch('sha256:[a-f0-9]{64}', image_id)
        candidate['services']['api']['image'] = image_id
        if args.check:
            print('Radar preflight aprovado; sem troca de API.'); return
        assert args.commit and re.fullmatch('[a-f0-9]{40}', args.commit)
        previous_manual = (STATE / 'active.manual.json').read_text() if (STATE / 'active.manual.json').exists() else None
        previous_result = (ROOT / 'radar-result.json').read_text() if (ROOT / 'radar-result.json').exists() else None
        if args.mode != 'radar-restore': radar_save('radar-previous.json', original)
        path = radar_save('radar-active.json', candidate)
        try:
            log('Trocando a API e aguardando health check.')
            up(path); healthy(image_id); radar_assert_running(candidate, inspect())
            metadata = {'mode': args.mode, 'commit': args.commit, 'image': image_id,
                        'configuration': str(path), 'at': time.time()}
            radar_save('radar-result.json', metadata)
            temporary = STATE / 'active.manual.radar.tmp'
            temporary.write_text(json.dumps(metadata)); temporary.chmod(0o600)
            temporary.replace(STATE / 'active.manual.json')
        except Exception as candidate_error:
            restored = radar_save('radar-failed-previous.json', original)
            _rollback_api(restored, before['Image'], original, candidate_error)
            radar_save('radar-active.json', original)
            if previous_result is not None: radar_save('radar-result.json', json.loads(previous_result))
            else: (ROOT / 'radar-result.json').unlink(missing_ok=True)
            if previous_manual is not None:
                temporary = STATE / 'active.manual.radar.tmp'
                temporary.write_text(previous_manual); temporary.chmod(0o600); temporary.replace(STATE / 'active.manual.json')
            raise
        print('Radar release confirmado; somente API alterada. Tickets nao confirmam entrega.')

# O .env do servidor e a fonte das variaveis da API: no deploy da main, chave
# nova ou alterada entra na configuracao ativa sem injecao manual. Ficam fora
# as portas publicadas dos servicos vizinhos (o valor interno e outro), a
# identidade do runtime e os prefixos com release propria e validacao
# dedicada (Radar, PhysicalEta, shadow). Radar__Push__BaseUrl e excecao
# porque ja nasce do .env. Remover a linha do .env nao remove da API: a
# mesclagem so adiciona e altera, nunca apaga. Unica excecao e ENV_PURGE,
# variavel de fonte descontinuada que sai da configuracao ativa no deploy
# e nao volta pelo .env; o rollback restaura o ambiente anterior inteiro.
ENV_DENY = {'path', 'home', 'aspnetcore_environment', 'dotnet_environment', 'aspnetcore_urls',
            'postgres_port', 'redis_port', 'redis_maxmemory',
            'redis_container_memory_limit', 'redis_container_memory_reservation'}
ENV_DENY_PREFIXES = ('physicaleta__', 'historicaletashadow__')
ENV_PURGE = {'gps__api__base_url'}  # endpoint SPPO Zirix, descontinuado

def parse_dotenv(text):
    """Le atribuicoes literais; nunca executa nem interpola o arquivo."""
    values = {}
    for line in text.splitlines():
        match = re.match(r'^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$', line)
        if not match:
            continue
        key, raw = match.groups(); raw = raw.strip()
        if raw.startswith(('"', "'")):
            quoted = re.fullmatch(r'''(["'])(.*?)\1\s*(?:#.*)?''', raw)
            assert quoted is not None, 'Valor entre aspas invalido no arquivo de ambiente: ' + key
            value = quoted[2]
        else:
            value = re.split(r'\s+#', raw, maxsplit=1)[0].rstrip()
        values[key] = value  # ultima ocorrencia vence, como no Compose
    return values

def server_env_updates(values, current):
    """Somente o que muda na API: chave de configuracao (com __) ou ja presente."""
    by_fold = {}
    for key in current:
        by_fold.setdefault(key.casefold(), key)
    updates = {}
    for key, value in values.items():
        folded = key.casefold()
        if folded in ENV_DENY or folded in ENV_PURGE or folded.startswith(ENV_DENY_PREFIXES):
            continue
        if folded.startswith('radar__') and folded != 'radar__push__baseurl':
            continue
        target = key if key in current else by_fold.get(folded, key)
        if '__' not in key and target not in current:
            continue
        if value == '' or current.get(target) == value:
            continue  # vazio nao apaga valor congelado
        # O Compose interpola $ no arquivo gerado; valor assim aborta antes
        # de qualquer troca, nomeando a chave e nunca o valor.
        assert '$' not in value, 'Valor com $ nao entra pelo deploy: ' + target
        updates[target] = value
    return updates

def read_server_env_updates(current):
    if not ENV_FILE.is_file():
        print('Arquivo de ambiente do servidor nao encontrado; configuracao congelada mantida.')
        return {}
    return server_env_updates(parse_dotenv(ENV_FILE.read_text(encoding='utf-8-sig')), current)

# Migrations no deploy: a imagem candidata verifica as pendentes com o
# ambiente que ela mesma vai usar. Havendo pendente, backup do banco vem
# antes de aplicar, e a aplicacao acontece antes da troca da API: falha em
# qualquer passo aborta o deploy com a API antiga intacta. Migration
# destrutiva sem liberacao versionada no repositorio bloqueia no comando
# da imagem (codigo 2). Rollback de imagem nao reverte migration aditiva,
# que por desenho nao quebra a API anterior.
MIGRATION_BACKUPS_KEPT = 3

def _limpar_orfaos_migrations():
    # Deploy interrompido por timeout pode deixar o container candidato
    # vivo (antes de 2026-12-29 ele nem tinha nome): ele segue consumindo
    # CPU/memoria no servidor fraco e cada nova tentativa compete com o
    # orfao, ate estourar o timeout de novo. Sob o lock do deploy, nenhum
    # container com --deploy-migrations deveria existir: remove todos,
    # nomeados ou nao, antes de verificar qualquer coisa.
    try:
        ids = run(['docker', 'ps', '-aq'], 30).split()
        if not ids:
            return []
        detalhes = run(['docker', 'inspect', '--format',
                        '{{.Id}} {{.Name}} {{json .Config.Cmd}} '
                        '{{json .Config.Entrypoint}}'] + ids, 30)
    except Exception as error:
        raise RuntimeError('Nao foi possivel listar containers para limpar '
                           'orfaos de migrations (%s); deploy abortado antes '
                           'da troca, API antiga intacta.'
                           % type(error).__name__) from None
    removidos = []
    for linha in detalhes.splitlines():
        partes = linha.split(' ', 2)
        if len(partes) < 2:
            continue
        container_id, nome = partes[0], partes[1].lstrip('/')
        comando = partes[2] if len(partes) > 2 else ''
        if ('--deploy-migrations' not in comando
                and not nome.startswith('noponto-deploy-migrations-')):
            continue
        try:
            run(['docker', 'rm', '-f', container_id], 60)
        except Exception:
            continue
        removidos.append(nome)
        log('Migrations: container orfao removido: ' + nome)
    return removidos

def _verificar_pendentes_sql(migration_ids):
    # Verificar nao precisa subir container candidato: os ids declarados
    # vem do checkout do commit sendo deployado (ssh-deploy.sh) e as
    # aplicadas saem por SQL no Postgres que ja esta no ar. Subir um .NET
    # novo so para listar pendentes estourou 240 s duas vezes seguidas em
    # 2026-12-29 (run 478), competindo com API, Postgres e orfaos no
    # servidor fraco. O container candidato so entra para aplicar.
    ids = sorted(set(migration_ids))
    assert ids and all(re.fullmatch(r'[0-9]{14}_[A-Za-z0-9_]+', i) for i in ids), \
        'Ids de migration invalidos vindos do CI.'
    def consultar(sql):
        try:
            return run(['docker', 'exec', 'transporte_postgres', 'sh', '-c',
                        'PGOPTIONS="-c statement_timeout=30000 '
                        '-c lock_timeout=5000" psql -U "$POSTGRES_USER" '
                        '-d "$POSTGRES_DB" -Atc "$1"', 'sh', sql], 60)
        except subprocess.TimeoutExpired:
            raise RuntimeError('Migrations do deploy: verificar via SQL '
                               'estourou 60 s; deploy abortado antes da '
                               'troca, API antiga intacta.') from None
        except subprocess.CalledProcessError:
            raise RuntimeError('Migrations do deploy: verificar via SQL '
                               'falhou no Postgres; deploy abortado antes '
                               'da troca, API antiga intacta.') from None
    log('Migrations: verificando pendentes via SQL no Postgres, '
        'sem container candidato.')
    existe = consultar(
        "SELECT to_regclass('\"__EFMigrationsHistory\"') IS NOT NULL").strip()
    if existe != 't':
        return ids
    aplicadas = set(consultar(
        'SELECT "MigrationId" FROM "__EFMigrationsHistory"').split())
    return [i for i in ids if i not in aplicadas]

def _migration_command(image, env_file, mode, timeout=240):
    # Container com nome unico: no timeout, matar o cliente docker nao mata
    # o container, que seguiria consumindo CPU/memoria e segurando conexao
    # no servidor fraco (deploy de 2026-12-29 estourou 300 s no verificar
    # sem explicar nada e podendo deixar orfao). O nome permite remover o
    # orfao e o erro nomeia modo e timeout, com a API antiga intacta.
    # verificar e so leitura e idempotente: uma segunda tentativa apos
    # limpar o orfao. aplicar nunca repete: pode estar no meio de uma
    # migration, entao falha nomeada e o deploy aborta como antes.
    tentativas = 2 if mode == 'verificar' else 1
    for tentativa in range(1, tentativas + 1):
        nome = 'noponto-deploy-migrations-' + uuid.uuid4().hex[:12]
        try:
            return _run_streaming(
                ['docker', 'run', '--rm', '--name', nome,
                 '--network', 'container:noponto_api',
                 '--env-file', str(env_file),
                 # GC de servidor num container descartavel so disputa
                 # CPU/memoria com a API; workstation basta aqui.
                 '--env', 'DOTNET_gcServer=0', image,
                 '--deploy-migrations', mode], timeout,
                'Migrations (' + mode + ')')
        except subprocess.TimeoutExpired:
            try:
                run(['docker', 'rm', '-f', nome], 60)
            except Exception:
                pass  # ja removido pelo --rm ou docker indisponivel
            if tentativa < tentativas:
                log('Migrations: verificar estourou %d s; container removido, '
                    'tentando de novo.' % timeout)
                continue
            raise RuntimeError(
                'Migrations do deploy: %s estourou o timeout de %d s '
                '(%d tentativa(s)); container removido, deploy abortado '
                'antes da troca, API antiga intacta.'
                % (mode, timeout, tentativas)) from None
        except subprocess.CalledProcessError as error:
            # A saida do comando so traz ids de migration e status, sem segredo.
            detail = (error.output or '').strip().splitlines()
            raise RuntimeError('Migrations do deploy falharam (' + mode + '): '
                               + (detail[-1] if detail else 'sem detalhe')) from None

# O banco passa de 20 GB, quase tudo historico operacional regeneravel
# (posicoes, passagens, telemetria). Dump completo com compressao padrao
# em um nucleo do servidor caseiro estourou 600 s em 2026-12-21 e abortou
# o deploy antes da migration. O backup pre-migration protege estrutura e
# dado de negocio contra migration ruim; historico regeneravel entra so
# com schema, sem dados. Compressao leve (-Z1) troca tamanho por CPU, que
# e o recurso escasso aqui.
# Em 2026-12-25 o backup leve estourou os 420 s de novo (job de 7m57s,
# API antiga intacta): os agregados criados depois de 2026-12-21
# (trechos/candidato do shadow, frequencia, perfil Jae importado e
# coleta) e o estado operacional de viagem nao estavam na exclusao e o
# banco seguiu crescendo. Entram so tabelas derivadas, importadas ou de
# estado operacional regeneravel pelo fluxo de GPS; conta, reportes,
# radar, cadastros e tarifas continuam inteiros no dump. Timeout de
# 600 s: o job de deploy tem teto de 900 s e o restante da run que
# EventosViagem continua excluida mesmo no PR que dropa a tabela: o backup
# roda antes da migration, com a tabela ainda presente e 28 GB de dados;
# o arquivo integral dela e o dump separado no HD, conferido antes do merge.
# falhou somou cerca de 1 min, entao sobra folga para aplicar a
# migration e o health check depois do backup.
BACKUP_TIMEOUT_SEGUNDOS = 600
BACKUP_SEM_DADOS = (
    'PosicoesVeiculo', 'HistoricoPassagens', 'EventosViagem',
    'TelemetriasVeiculoMl', 'PrevisoesEtaV2',
    'PositionCorrectionShadowOrigins', 'EtaShadowAgregados',
    'EtaShadowSerieHora', 'EtaTrechosAgregados', 'EtaCandidatoSerieDia',
    'FrequenciaAgregados', 'FrequenciaDiariaAgregados',
    'JaePerfilAgregados', 'ColetaContinuidadeAgregados',
    'ViagensOperacionais', 'OutboxViagens',
)

BACKUP_HD_MOUNT = pathlib.Path('/mnt/backup')
BACKUP_HD_DIR = BACKUP_HD_MOUNT / 'noponto-deploy-backups'
BACKUP_HD_MINIMO_LIVRE_BYTES = 5 * 1024 ** 3

def _diretorio_backup():
    # Destino explicito manda, mas falha nele aborta: cair em silencio para
    # outro disco esconderia configuracao errada. Sem destino explicito, o
    # HD em /mnt/backup e obrigatorio quando o ponto de montagem existe:
    # se ele nao estiver montado, mkdir criaria a pasta no SSD da raiz e o
    # dump pre-migration disputaria os poucos GB livres com o Postgres.
    # Nesse caso aborta antes da migration, sem fallback para o SSD. A
    # pasta de estado antiga so vale em maquina sem o ponto de montagem.
    configurado = os.environ.get('NOPONTO_DEPLOY_BACKUP_DIR', '').strip()
    if configurado:
        candidato = pathlib.Path(configurado)
        try:
            candidato.mkdir(mode=0o700, parents=True, exist_ok=True)
        except OSError:
            raise AssertionError(
                'Backup pre-migration: NOPONTO_DEPLOY_BACKUP_DIR nao e '
                'gravavel; deploy abortado antes da migration.') from None
        if not os.access(candidato, os.W_OK):
            raise AssertionError(
                'Backup pre-migration: NOPONTO_DEPLOY_BACKUP_DIR nao e '
                'gravavel; deploy abortado antes da migration.')
        return candidato
    if BACKUP_HD_MOUNT.exists():
        if not os.path.ismount(BACKUP_HD_MOUNT):
            raise AssertionError(
                'Backup pre-migration: /mnt/backup existe mas nao esta '
                'montado; nao gravar no SSD da raiz, deploy abortado '
                'antes da migration.')
        try:
            BACKUP_HD_DIR.mkdir(mode=0o700, parents=True, exist_ok=True)
            livre = shutil.disk_usage(BACKUP_HD_DIR).free
            mesmo_fs = BACKUP_HD_DIR.stat().st_dev == BACKUP_HD_MOUNT.stat().st_dev
            fs_raiz = pathlib.Path('/').stat().st_dev
        except OSError:
            raise AssertionError(
                'Backup pre-migration: HD em /mnt/backup nao e gravavel; '
                'deploy abortado antes da migration.') from None
        if (not os.access(BACKUP_HD_DIR, os.W_OK) or not mesmo_fs
                or BACKUP_HD_DIR.stat().st_dev == fs_raiz):
            raise AssertionError(
                'Backup pre-migration: destino nao esta no HD montado em '
                '/mnt/backup; nao gravar no SSD da raiz, deploy abortado '
                'antes da migration.')
        if livre < BACKUP_HD_MINIMO_LIVRE_BYTES:
            raise AssertionError(
                'Backup pre-migration: menos de 5 GB livres no HD em '
                '/mnt/backup; deploy abortado antes da migration.')
        return BACKUP_HD_DIR
    candidato = STATE / 'backups'
    try:
        candidato.mkdir(mode=0o700, parents=True, exist_ok=True)
    except OSError:
        raise AssertionError(
            'Backup pre-migration sem diretorio gravavel; '
            'deploy abortado antes da migration.') from None
    if not os.access(candidato, os.W_OK):
        raise AssertionError(
            'Backup pre-migration sem diretorio gravavel; '
            'deploy abortado antes da migration.')
    return candidato

def _backup_banco(commit):
    backups = _diretorio_backup()
    log('Backup pre-migration: destino ' + str(backups))
    stamp = time.strftime('%Y%m%d-%H%M%S', time.gmtime())
    target = backups / ('pre-migration-' + stamp + '-' + commit[:12] + '.dump')
    temporary = target.with_suffix('.dump.tmp')
    exclude = ' '.join('--exclude-table-data=\\"%s\\"' % nome
                       for nome in BACKUP_SEM_DADOS)
    comando = ('pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc -Z1 '
               + exclude)
    inicio = time.monotonic()
    try:
        with temporary.open('wb') as sink:
            # Grupo proprio: no timeout, mata o grupo inteiro para nao
            # deixar pg_dump orfao segurando disco nem o lock do deploy.
            processo = subprocess.Popen(
                ['docker', 'exec', 'transporte_postgres', 'sh', '-c', comando],
                stdout=sink, stderr=subprocess.DEVNULL,
                start_new_session=True)
            try:
                while True:
                    try:
                        codigo = processo.wait(timeout=60)
                        break
                    except subprocess.TimeoutExpired:
                        decorrido = int(time.monotonic() - inicio)
                        if decorrido >= BACKUP_TIMEOUT_SEGUNDOS:
                            raise
                        tamanho = temporary.stat().st_size // (1024 * 1024)
                        log('Backup pre-migration: %d MB gravados em %d s.'
                            % (tamanho, decorrido))
            except subprocess.TimeoutExpired:
                import signal
                os.killpg(processo.pid, signal.SIGKILL)
                processo.wait()
                # Matar o cliente docker nao mata o pg_dump dentro do
                # container; encerra ele la dentro tambem.
                subprocess.run(
                    ['docker', 'exec', 'transporte_postgres', 'sh', '-c',
                     'pkill -9 pg_dump || true'],
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                    timeout=30)
                raise AssertionError(
                    'Backup pre-migration estourou o timeout de %d s '
                    'gravando o dump; deploy abortado antes da migration, '
                    'API antiga intacta.' % BACKUP_TIMEOUT_SEGUNDOS) from None
        if codigo != 0 or temporary.stat().st_size == 0:
            raise AssertionError(
                'Backup pre-migration falhou (pg_dump saiu com codigo %d); '
                'deploy abortado antes da migration.' % codigo)
        temporary.chmod(0o600)
        temporary.replace(target)
    except AssertionError:
        temporary.unlink(missing_ok=True)
        raise
    except Exception:
        temporary.unlink(missing_ok=True)
        raise AssertionError(
            'Backup pre-migration falhou ao gravar o dump; '
            'deploy abortado antes da migration.') from None
    antigos = sorted(backups.glob('pre-migration-*.dump'))
    for old in antigos[:-MIGRATION_BACKUPS_KEPT]:
        old.unlink(missing_ok=True)
    return target

def aplicar_migrations_deploy(image, environment, commit, migration_ids=None):
    env_file = STATE / 'migration.env'
    lines = []
    for key, value in environment.items():
        value = str(value)
        assert '\n' not in value and '\r' not in value
        lines.append(key + '=' + value)
    env_file.write_text('\n'.join(lines) + '\n'); env_file.chmod(0o600)
    try:
        _limpar_orfaos_migrations()
        if migration_ids:
            pending = _verificar_pendentes_sql(migration_ids)
        else:
            # Sem ids do CI (chamada antiga/manual), volta ao verificar
            # na imagem candidata. 240 s por tentativa (2 no verificar).
            log('Migrations: verificando pendentes na imagem candidata.')
            output = _migration_command(image, env_file, 'verificar', 240)
            pending = [line.split(' ', 1)[1] for line in output.splitlines()
                       if line.startswith('PENDENTE ')]
        if not pending:
            print('Migrations: nenhuma pendente.')
            return []
        log('Migrations pendentes: ' + ', '.join(pending))
        log('Backup pre-migration: gravando dump do banco.')
        backup = _backup_banco(commit)
        print('Backup pre-migration gravado: ' + backup.name)
        log('Migrations: aplicando antes da troca da API.')
        _migration_command(image, env_file, 'aplicar', 600)
        print('Migrations aplicadas antes da troca da API.')
        return pending
    finally:
        env_file.unlink(missing_ok=True)

def ci_release(args):
    """Promote one digest using the same frozen configuration, lock and API rollback.

    A configuracao congelada continua mandando em mounts, portas e no resto do
    ambiente; o .env do servidor so adiciona e altera variaveis da API, e o
    rollback restaura imagem e ambiente anteriores a mesclagem.
    """
    global ROOT, STATE
    assert re.fullmatch(r'ghcr\.io/guilhermedesales/noponto-api@sha256:[a-f0-9]{64}', args.image or '')
    assert re.fullmatch('[a-f0-9]{40}', args.commit or '')
    assert args.sequence and re.fullmatch('[1-9][0-9]{0,19}', args.sequence)
    STATE = ROOT = pathlib.Path(args.state)
    radar_private(STATE, directory=True)
    os.umask(0o077)
    # --check does not create a lock file or any other remote artifact.
    with deploy_lock(STATE / 'deploy.lock', check=args.check):
        metadata_path = STATE / 'active.manual.json'; radar_private(metadata_path)
        metadata = json.loads(metadata_path.read_text())
        config = pathlib.Path(metadata['configuration']); radar_private(config)
        original = json.loads(config.read_text()); before = inspect()
        # Manual releases may have replaced only the image since the last metadata update.
        original['services']['api']['image'] = before['Image']
        radar_assert_running(original, before)
        api = original['services']['api']
        assert not api.get('build') and not api.get('command') and not api.get('entrypoint')
        assert api.get('environment', {}).get('ASPNETCORE_ENVIRONMENT') == 'Production'
        actual = dict(item.split('=', 1) for item in before['Config']['Env'])
        for prefix in ('PhysicalEta__', 'HistoricalEtaShadow__'):
            select = lambda env: {k: str(v) for k, v in env.items() if k.replace(':', '__').lower().startswith(prefix.lower())}
            assert select(actual) == select(api.get('environment', {}))
        # Freeze image defaults and manually injected variables too, not only Compose entries.
        api['environment'] = actual
        for volume in api.get('volumes', []):
            if volume['target'] in RADAR_FILES: radar_private(pathlib.Path(volume['source']))
        # Nomes das chaves no log, valores nunca. No --check so relata.
        updates = read_server_env_updates(actual)
        print('Ambiente do servidor aplicado na API: ' + ', '.join(sorted(updates))
              if updates else 'Ambiente do servidor sem alteracoes para a API.')
        removals = [key for key in actual if key.casefold() in ENV_PURGE]
        if removals:
            print('Variavel de fonte descontinuada removida da API: ' + ', '.join(sorted(removals)))
        marker = STATE / 'active.run'
        previous_sequence = marker.read_text() if marker.exists() else None
        if previous_sequence is not None:
            assert re.fullmatch('[0-9]+', previous_sequence.strip())
            # A sequencia e o run_id do workflow: rerun mantem o mesmo valor.
            # Mesma sequencia so passa sendo a mesma release ja aplicada
            # (commit e digest iguais aos do metadata), reaplicando o
            # ambiente do servidor. Sequencia menor, ou igual com outra
            # release, continua recusada.
            same_release = (metadata.get('commit') == args.commit
                            and metadata.get('digest') == args.image)
            assert int(args.sequence) > int(previous_sequence) or (
                int(args.sequence) == int(previous_sequence) and same_release), \
                'Release antiga ou ja processada recusada.'
        if args.check:
            print('CI preflight aprovado: composicao ativa, mounts, Radar, PhysicalEta e Shadow preservados.'); return
        # Keep rollback bytes locally even if the previous registry reference has changed.
        run(['docker', 'image', 'inspect', '--format', '{{.Id}}', before['Image']])
        run(['docker', 'image', 'tag', before['Image'], 'noponto-api:rollback-' + before['Image'][7:]])
        log('Baixando imagem candidata.')
        run(['docker', 'pull', args.image], 300)
        image_id = run(['docker', 'image', 'inspect', '--format', '{{.Id}}', args.image]).strip()
        assert re.fullmatch('sha256:[a-f0-9]{64}', image_id)
        candidate = copy.deepcopy(original); candidate['services']['api']['image'] = args.image
        candidate['services']['api']['environment'].update(updates)
        for key in removals:
            candidate['services']['api']['environment'].pop(key, None)
        assert candidate['services']['api']['environment'].get('ASPNETCORE_ENVIRONMENT') == 'Production'
        # Backup e migrations antes de gravar estado ou trocar a API:
        # falha aqui aborta com a API antiga e o metadata intactos.
        ids = [i for i in (getattr(args, 'migration_ids', '') or '').split(',')
               if i]
        aplicar_migrations_deploy(args.image,
                                  candidate['services']['api']['environment'],
                                  args.commit, ids or None)
        radar_save('ci-previous.json', original)
        path = radar_save('ci-active.json', candidate)
        import signal
        def interrupted(signum, frame): raise RuntimeError('CI release interrupted')
        for signum in (signal.SIGHUP, signal.SIGINT, signal.SIGTERM): signal.signal(signum, interrupted)
        try:
            log('Trocando a API e aguardando health check.')
            up(path); healthy(image_id); radar_assert_running(candidate, inspect())
            radar_save('active.manual.json', {'mode': 'ci', 'commit': args.commit, 'image': image_id,
                'configuration': str(path), 'digest': args.image, 'at': time.time()})
            temporary = STATE / 'active.run.tmp'
            temporary.write_text(args.sequence + '\n'); temporary.chmod(0o600); temporary.replace(marker)
        except BaseException as candidate_error:
            restored = STATE / 'ci-previous.json'
            _rollback_api(restored, before['Image'], original, candidate_error)
            radar_save('ci-active.json', original)
            radar_save('active.manual.json', metadata)
            if previous_sequence is not None:
                temporary = STATE / 'active.run.tmp'; temporary.write_text(previous_sequence); temporary.replace(marker)
            else: marker.unlink(missing_ok=True)
            raise
        # Fora do try do rollback e so depois do health e do estado
        # gravados: mantem a candidata e o rollback imediato, apaga
        # tags/digests antigos da API. Falha aqui nao desfaz o deploy.
        _podar_imagens_antigas({image_id, before['Image']},
                               {'ghcr.io/guilhermedesales/noponto-api', 'noponto-api'})
        print('CI release confirmado; somente API atualizada.')


def main():
    parser = argparse.ArgumentParser(); parser.add_argument('mode', choices=['activate', 'rollback-flag', 'restore-base',
        'radar-activate', 'radar-disable', 'radar-restore', 'ci'])
    parser.add_argument('--commit'); parser.add_argument('--config'); parser.add_argument('--image')
    parser.add_argument('--state'); parser.add_argument('--sequence'); parser.add_argument('--migration-ids'); parser.add_argument('--radar-overlay'); parser.add_argument('--check', action='store_true'); args = parser.parse_args()
    if args.mode == 'ci': return ci_release(args)
    if args.mode.startswith('radar-'): return radar_release(args)
    assert not (args.config or args.image or args.radar_overlay or args.check), 'Radar arguments require a Radar mode'
    os.umask(0o077)
    with deploy_lock(STATE / 'deploy.lock'):
        before = inspect(); before_image = before['Image']
        if args.mode == 'activate':
            assert args.commit and len(args.commit) == 40
            assert not (ROOT / 'activated.json').exists(), 'Already activated'
            base = json.loads(BASE.read_text()); api = base['services']['api']
            assert api['image'] == before['Config']['Image'], 'Production base changed'
            env = dict(x.split('=', 1) for x in before['Config']['Env'])
            assert all(env.get(k) == str(v) for k, v in api.get('environment', {}).items()), 'Production environment drift'
            assert not before['State']['OOMKilled'] and before['State']['Running']
            save('original.json', base)
            if (STATE/'active.manual.json').exists(): shutil.copy2(STATE/'active.manual.json',ROOT/'original-active.manual.json')
            tag = 'noponto-api:eta-hybrid-2i-' + args.commit[:12]
            (ROOT / 'Dockerfile').write_text('FROM ' + api['image'] + '\nCOPY NoPonto.dll NoPonto.pdb /app/\nLABEL org.opencontainers.image.revision="' + args.commit + '" org.opencontainers.image.version="eta-hybrid-v1-2i"\n')
            run(['docker', 'build', '--network=none', '--pull=false', '-t', tag, str(ROOT)], 180)
            candidate = copy.deepcopy(base); candidate['services']['api']['image'] = tag
            candidate['services']['api']['environment'].update(PhysicalEta__HybridPublicEnabled='true', PhysicalEta__HybridFixedReferenceKmh='20')
            path = save('active.json', candidate)
        else:
            active = json.loads((ROOT / 'active.json').read_text())
            assert before['Config']['Image'] == active['services']['api']['image'], 'Another release is active'
            if args.mode == 'restore-base':
                path = ROOT / 'original.json'
            else:
                active['services']['api']['environment']['PhysicalEta__HybridPublicEnabled'] = 'false'
                path = save('active.json', active)
        try:
            up(path)
            expected = json.loads(path.read_text())['services']['api']['image']
            image_id = run(['docker', 'image', 'inspect', '--format', '{{.Id}}', expected]).strip()
            healthy(image_id)
        except Exception:
            original=json.loads((ROOT / 'original.json').read_text())
            original_id=run(['docker','image','inspect','--format','{{.Id}}',original['services']['api']['image']]).strip()
            up(ROOT / 'original.json'); healthy(original_id)
            print('Activation failed: pre-release API restored; no dependency service changed.')
            raise
        published_commit=args.commit or inspect()['Config'].get('Labels',{}).get('org.opencontainers.image.revision')
        metadata = {'mode': args.mode, 'commit': published_commit, 'image': image_id,
                    'configuration': str(path), 'at': time.time(), 'dllSha256': hashlib.sha256((ROOT / 'NoPonto.dll').read_bytes()).hexdigest()}
        save('activated.json', metadata)
        save('result.json', metadata)
        metadata['hybridPublicEnabled']=str(json.loads(path.read_text())['services']['api'].get('environment',{}).get('PhysicalEta__HybridPublicEnabled','false')).lower()=='true'
        temporary=STATE/'active.manual.eta-2i.tmp'
        temporary.write_text(json.dumps(metadata));temporary.chmod(0o600)
        temporary.replace(STATE/'active.manual.json')
        print(json.dumps(metadata))

if __name__ == '__main__':
    try: main()
    except Exception as error:
        # Never echo subprocess output: Compose/SQL/provider errors may include secrets.
        # AssertionError carries only our own messages (paths, key names, modes).
        detail = str(error) if isinstance(error, AssertionError) and str(error) else ''
        print('Release failed:', type(error).__name__, detail); raise SystemExit(1)
