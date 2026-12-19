using NoPonto.Application.Radar;
using StackExchange.Redis;

namespace NoPonto.Data.Repositories;

/// <summary>Todos os dados Radar compartilham hash tag própria; nenhuma chave de GPS/ETA é usada.</summary>
public sealed class RadarRedisStore(IConnectionMultiplexer redis) : IRadarStore
{
    internal const string Prefix = "noponto:radar:v1:{radar}:";
    public async Task<RadarStoreResult> ExecutarAsync(RadarCommand command, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var result = (RedisResult[])(await redis.GetDatabase().ScriptEvaluateAsync(Script,
                [Prefix + "installation:" + command.InstalacaoId.ToString("N"),
                 Prefix + "session:" + command.InstalacaoId.ToString("N"), Prefix + "stops", Prefix + "registrations", Prefix + "active",
                 Prefix + "occurrence:" + command.SessaoId?.ToString("N")],
                [command.Operacao, command.InstalacaoId.ToString("D"), command.Verificador,
                 command.Payload, command.Revisao, command.SessaoId?.ToString("D") ?? "", command.MaxRegistros, Prefix, command.MaxSessoes,
                 command.OcorrenciaMs, command.Origem, command.ProgramacaoId?.ToString("D") ?? "",
                 command.BaseFimMs]))!;
            return new((int)result[0], (string?)result[1] ?? "");
        }
        catch (RedisException)
        {
            // Não propagar mensagens da conexão ou argumentos do script a logs/respostas.
            throw new RadarException(503, "radar_temporariamente_indisponivel");
        }
    }

    internal const string Script = """
        local time = redis.call('TIME')
        local now = tonumber(time[1])*1000 + math.floor(tonumber(time[2])/1000)
        local op, owner, verifier = ARGV[1], ARGV[2], ARGV[3]
        local prefix = ARGV[8]
        local credentialLifetime = 15552000000 -- 180 dias
        local retention = 86400000 -- metadados encerrados/expirados: até 24h extras
        local function stopKey(stop) return prefix .. 'stop:' .. stop end
        local ownerN = string.gsub(owner,'-','')
        local tokenKey = prefix .. 'push:token:' .. ownerN
        local challengeKey = prefix .. 'push:challenge:' .. ownerN
        local function dropPush()
            redis.call('DEL',challengeKey)
            local fingerprint = redis.call('HGET',tokenKey,'fingerprint')
            if fingerprint and redis.call('GET',prefix .. 'push:owner:' .. fingerprint) == owner then
                redis.call('DEL',prefix .. 'push:owner:' .. fingerprint)
            end
            local pending = prefix .. 'push:pending-owner:' .. ownerN
            for _,id in ipairs(redis.call('SMEMBERS',pending)) do
                redis.call('DEL',prefix .. 'push:receipt:' .. id)
                redis.call('ZREM',prefix .. 'push:pending',id)
            end
            redis.call('DEL',tokenKey,pending,prefix .. 'push:state:' .. ownerN)
        end
        local function encode(s)
            local json = cjson.encode(s)
            -- Redis Lua 5.1 perde a distinção entre tabela vazia e array JSON vazio.
            return (string.gsub(json, '"linhasPrioritarias":%{%}', '"linhasPrioritarias":[]'))
        end
        local function iso(ms)
            return os.date('!%Y-%m-%dT%H:%M:%S', math.floor(ms/1000))
                .. string.format('.%03dZ', ms % 1000)
        end
        -- Sessao unica: a recusa identifica a sessao ativa e a origem e o
        -- fim dela; nada e substituido.
        local function conflitoSessao(s)
            return cjson.encode({codigo='sessao_ja_ativa',
                motivo='Já existe um monitoramento ativo nesta instalação.',
                sessaoAtiva={sessaoId=s.sessaoId, origem=s.origem or 'manual',
                    programacaoId=s.programacaoId or cjson.null,
                    inicioUtc=iso(s.inicioEmMs or s.criadaEmMs),
                    fimUtc=iso(s.expiraEmMs)}})
        end
        local function removeIndex(s)
            redis.call('ZREM', KEYS[5], owner)
            redis.call('ZREM', stopKey(s.paradaId), owner)
            if redis.call('ZCARD', stopKey(s.paradaId)) == 0 then
                redis.call('DEL', stopKey(s.paradaId))
                redis.call('ZREM', KEYS[3], s.paradaId)
            end
        end
        if op == 'register' then
            local day = math.floor(now/86400000)
            local oldDay = redis.call('HGET', KEYS[4], 'day')
            if oldDay ~= tostring(day) then
                redis.call('HSET', KEYS[4], 'day', day, 'count', 0)
            end
            if tonumber(redis.call('HGET', KEYS[4], 'count')) >= tonumber(ARGV[7]) then
                return {429, 'limite_de_registros'}
            end
            if redis.call('EXISTS', KEYS[1]) == 1 then return {409, 'instalacao_existente'} end
            redis.call('HINCRBY', KEYS[4], 'count', 1)
            redis.call('PEXPIRE', KEYS[4], 172800000)
            redis.call('HSET', KEYS[1], 'verifier', verifier, 'expires', now+credentialLifetime)
            redis.call('PEXPIRE', KEYS[1], credentialLifetime)
            return {201, tostring(now+credentialLifetime)}
        end
        if op == 'end-warning-claim' then
            -- Reserva as sessoes que terminam em ate 10 min e ainda nao
            -- foram avisadas neste fim. O estado vive na propria sessao:
            -- enviando:{fimMs}:{claimUnix}:{tentativa},
            -- enviado:{fimMs} e falha:{fimMs}:{tentativa}:{proximaUnix}.
            local due = redis.call('ZRANGEBYSCORE', KEYS[5],
                '(' .. (now + 60000), now + 600000, 'LIMIT', 0, 100)
            local claims = {}
            for _, ownerId in ipairs(due) do
                local key = prefix .. 'session:' .. string.gsub(ownerId, '-', '')
                local rawSession = redis.call('GET', key)
                if rawSession then
                    local s = cjson.decode(rawSession)
                    if s.estado == 'ativa' and s.expiraEmMs > now + 60000
                        and s.expiraEmMs <= now + 600000 then
                        local tentativa = nil
                        local aviso = s.avisoFim
                        if not aviso then
                            tentativa = 1
                        else
                            local estado, fimMs, a, b = string.match(aviso,
                                '^(%a+):(%d+):?(%d*):?(%d*)$')
                            if tonumber(fimMs) ~= s.expiraEmMs then
                                tentativa = 1
                            elseif estado == 'falha' and tonumber(a) < 3
                                and tonumber(b) * 1000 <= now then
                                tentativa = tonumber(a) + 1
                            elseif estado == 'enviando' and tonumber(b) < 3
                                and now - tonumber(a) * 1000 >= 180000 then
                                tentativa = tonumber(b) + 1
                            end
                        end
                        if tentativa then
                            local reserva = 'enviando:' .. s.expiraEmMs .. ':'
                                .. math.floor(now / 1000) .. ':' .. tentativa
                            s.avisoFim = reserva
                            redis.call('SET', key, encode(s), 'PX',
                                s.expiraEmMs - now + retention)
                            claims[#claims + 1] = {
                                instalacaoId = ownerId, sessaoId = s.sessaoId,
                                origem = s.origem or 'manual',
                                programacaoId = s.programacaoId or cjson.null,
                                inicioMs = s.inicioEmMs or s.criadaEmMs,
                                fimMs = s.expiraEmMs, reserva = reserva}
                        end
                    end
                end
            end
            if #claims == 0 then return {200, '[]'} end
            return {200, cjson.encode(claims)}
        end
        local stored = redis.call('HGET', KEYS[1], 'verifier')
        local expiry = tonumber(redis.call('HGET', KEYS[1], 'expires') or '0')
        -- Operações internas do worker: nunca recebem credencial nem são expostas por endpoint.
        local scheduled = op == 'scheduled-activate' or op == 'scheduled-activate-early' or op == 'scheduled-push-status' or op == 'scheduled-end' or op == 'extend-signed' or op == 'end-warning-result'
        if scheduled then verifier = stored or '' end
        -- Comparação de comprimento fixo sem saída antecipada por byte.
        local difference = 0
        if stored and string.len(stored) == string.len(verifier) then
            for i=1,string.len(stored) do
                if string.byte(stored,i) ~= string.byte(verifier,i) then difference = difference+1 end
            end
        else difference = 1 end
        if difference ~= 0 or expiry <= now then return {401, 'credencial_invalida'} end
        local scheduledActivate = op == 'scheduled-activate' or op == 'scheduled-activate-early'
        local earlyActivate = op == 'scheduled-activate-early'
        -- Uso programado bem-sucedido tambem renova: quem nao abre o app
        -- nao pode perder a credencial de 180 dias funcionando todo dia.
        local function renewCredential()
            redis.call('HSET', KEYS[1], 'expires', now+credentialLifetime)
            redis.call('PEXPIRE', KEYS[1], credentialLifetime)
            if redis.call('EXISTS',tokenKey)==1 then
                local ttl = math.min(7776000000,credentialLifetime)
                redis.call('PEXPIRE',tokenKey,ttl)
                local fingerprint = redis.call('HGET',tokenKey,'fingerprint')
                if fingerprint then redis.call('PEXPIRE',prefix .. 'push:owner:' .. fingerprint,ttl) end
            end
        end
        local function finish(status, payload)
            -- So o sucesso fica guardado na ocorrencia, para o executor
            -- recuperar a mesma sessao se o commit falhar. Falha nao
            -- guarda: sessao ativa, credencial invalida ou falha
            -- transitoria repetem dentro da janela de validade.
            if scheduledActivate and status < 400 then
                redis.call('SET', KEYS[6], cjson.encode({status,payload}), 'EX', 604800)
            end
            return {status,payload}
        end
        if op == 'scheduled-push-status' then op = 'push-status' end
        -- Encerra so a sessao com o id exato (ocorrencia silenciada pelo
        -- token assinado); sessao manual ou de outra programacao nao casa.
        if op == 'scheduled-end' then op = 'end' end
        local extendSigned = op == 'extend-signed'
        if extendSigned then op = 'extend' end
        if scheduledActivate then
            local previous = redis.call('GET', KEYS[6])
            if previous then return cjson.decode(previous) end
            -- Antecipar vale da janela do aviso previo (30 min, com 1 min
            -- de folga para relogio do servidor x Redis) ate o fim normal.
            if earlyActivate then
                if tonumber(ARGV[10])-now > 1860000 or tonumber(ARGV[10])+3600000 <= now then
                    return finish(409,'ocorrencia_fora_da_janela')
                end
            elseif tonumber(ARGV[10]) > now or tonumber(ARGV[10])+3600000 <= now then
                return finish(409,'ocorrencia_fora_da_janela')
            end
            op = 'activate'
        end
        local minute = math.floor(now/60000)
        if redis.call('HGET', KEYS[1], 'minute') ~= tostring(minute) then
            redis.call('HSET', KEYS[1], 'minute', minute, 'requests', 0)
        end
        if not scheduled and redis.call('HINCRBY', KEYS[1], 'requests', 1) > 120 then return {429, 'limite_de_operacoes'} end
        if op == 'installation' then return {200, tostring(expiry)} end
        if op == 'push-status' then
            -- Consulta autenticada na abertura estende o token: abrir o app
            -- todo dia nao pode deixar o token de 90 dias vencer.
            if not scheduled and redis.call('EXISTS',tokenKey)==1 then
                local ttl = math.min(7776000000,expiry-now)
                redis.call('PEXPIRE',tokenKey,ttl)
                local fingerprint = redis.call('HGET',tokenKey,'fingerprint')
                if fingerprint then redis.call('PEXPIRE',prefix .. 'push:owner:' .. fingerprint,ttl) end
            end
            return {200,cjson.encode({registered=redis.call('EXISTS',tokenKey)==1,
                possessionConfirmed=redis.call('HGET',tokenKey,'confirmed')=='1',
                nativeV1=redis.call('HGET',tokenKey,'nativeV1')=='1',
                tokenFingerprint=redis.call('HGET',tokenKey,'fingerprint') or '',
                revision=tonumber(redis.call('HGET',tokenKey,'revision') or '0')})}
        end
        if op == 'push-challenge' then
            local p = cjson.decode(ARGV[4])
            local pending = prefix .. 'push:pending'
            local owned = prefix .. 'push:pending-owner:' .. ownerN
            for _,id in ipairs(redis.call('SMEMBERS',owned)) do
                if redis.call('EXISTS',prefix .. 'push:receipt:' .. id)==0 then
                    redis.call('SREM',owned,id); redis.call('ZREM',pending,id)
                end
            end
            if redis.call('ZCARD',pending)>=tonumber(p.maxPending) or redis.call('SCARD',owned)>=32 then return {429,'push_pendencias_saturadas'} end
            local nextChallenge = tonumber(redis.call('HGET',KEYS[1],'nextChallenge') or '0')
            if nextChallenge > now then return {429,'push_confirmacao_aguarde'} end
            redis.call('HSET',KEYS[1],'nextChallenge',now+60000)
            redis.call('HSET',challengeKey,'enrollmentId',p.enrollmentId,'verifier',p.verifier,
                'encrypted',p.encrypted,'fingerprint',p.fingerprint,'nativeV1',p.nativeV1 and '1' or '0','attempts',0)
            redis.call('EXPIRE',challengeKey,120)
            local reservation = 'c:' .. p.enrollmentId
            redis.call('HSET',prefix .. 'push:receipt:' .. reservation,'owner',owner)
            redis.call('EXPIRE',prefix .. 'push:receipt:' .. reservation,120)
            redis.call('ZADD',pending,now+120000,reservation)
            redis.call('SADD',owned,reservation); redis.call('EXPIRE',owned,86400)
            return {202,''}
        end
        if op == 'push-challenge-authorize' or op == 'push-challenge-result' or op == 'push-confirm' then
            local p = cjson.decode(ARGV[4])
            if redis.call('HGET',challengeKey,'enrollmentId') ~= p.enrollmentId then
                if op=='push-challenge-result' then return {200,''} end
                return {409,'push_confirmacao_expirada'}
            end
            if op == 'push-challenge-authorize' then
                if redis.call('EXISTS',prefix .. 'push:halt')==1 then return {429,'push_pausado'} end
                local rateKey = prefix .. 'push:rate'
                if redis.call('HGET',rateKey,'minute')~=tostring(minute) then redis.call('HSET',rateKey,'minute',minute,'count',0) end
                if tonumber(redis.call('HGET',rateKey,'count') or '0')>=tonumber(p.limit) then return {429,'push_limite_confirmacoes'} end
                redis.call('HINCRBY',rateKey,'count',1); redis.call('EXPIRE',rateKey,120)
                return {200,''}
            end
            if op == 'push-challenge-result' then
                if p.status=='credentials' then redis.call('SET',prefix .. 'push:halt','credentials','EX',3600) end
                local pending = prefix .. 'push:pending'
                local owned = prefix .. 'push:pending-owner:' .. ownerN
                local reservation = 'c:' .. p.enrollmentId
                redis.call('DEL',prefix .. 'push:receipt:' .. reservation)
                redis.call('ZREM',pending,reservation); redis.call('SREM',owned,reservation)
                if p.status=='ticket' then
                    local id='r:' .. p.ticket
                    redis.call('HSET',prefix .. 'push:receipt:' .. id,'owner',owner,
                        'fingerprint',redis.call('HGET',challengeKey,'fingerprint'),'revision',-1)
                    redis.call('EXPIRE',prefix .. 'push:receipt:' .. id,86400)
                    redis.call('ZADD',pending,now+900000,id)
                    redis.call('SADD',owned,id); redis.call('EXPIRE',owned,86400)
                end
                -- O challenge não associa token nem prova entrega através do ticket.
                return {200,''}
            end
            local expected = redis.call('HGET',challengeKey,'verifier') or ''
            local diff = string.len(expected)==string.len(p.verifier) and 0 or 1
            for i=1,string.len(expected) do
                if string.byte(expected,i)~=string.byte(p.verifier,i) then diff=diff+1 end
            end
            if diff~=0 then
                if redis.call('HINCRBY',challengeKey,'attempts',1)>=5 then redis.call('DEL',challengeKey) end
                return {409,'push_confirmacao_invalida'}
            end
            local confirmed = {encrypted=redis.call('HGET',challengeKey,'encrypted'),
                fingerprint=redis.call('HGET',challengeKey,'fingerprint'),confirmed=true,
                nativeV1=redis.call('HGET',challengeKey,'nativeV1')=='1'}
            redis.call('DEL',challengeKey) -- consumo único, inclusive em conflito de propriedade
            ARGV[4]=cjson.encode(confirmed)
            op='push-put'
        end
        if op == 'push-delete' then
            dropPush()
            redis.call('HINCRBY',KEYS[1],'pushRevision',1)
            return {204,''}
        end
        if op == 'push-put' then
            local p = cjson.decode(ARGV[4])
            local reverse = prefix .. 'push:owner:' .. p.fingerprint
            local other = redis.call('GET',reverse)
            if other and other ~= owner then
                local otherN = string.gsub(other,'-','')
                if redis.call('HGET',prefix .. 'push:token:' .. otherN,'fingerprint') == p.fingerprint
                    and tonumber(redis.call('HGET',prefix .. 'installation:' .. otherN,'expires') or '0') > now then
                    return {409,'push_token_ja_associado'}
                end
            end
            -- Token de push dura 90 dias, igual ao de Avisos: quem so tem programacao
            -- nao revalida o token abrindo o app, entao 24h matava o alerta em silencio.
            local ttl = math.min(7776000000,expiry-now)
            if redis.call('HGET',tokenKey,'fingerprint') == p.fingerprint then
                -- Refresh idempotente: não invalidar claims, deduplicação ou receipts do mesmo destinatário.
                redis.call('HSET',tokenKey,'encrypted',p.encrypted,'nativeV1',p.nativeV1 and '1' or '0')
                if p.confirmed then redis.call('HSET',tokenKey,'confirmed','1') end
                redis.call('PEXPIRE',tokenKey,ttl)
                redis.call('SET',reverse,owner,'PX',ttl)
                return {200,redis.call('HGET',tokenKey,'revision')}
            end
            dropPush()
            local revision = redis.call('HINCRBY',KEYS[1],'pushRevision',1)
            redis.call('HSET',tokenKey,'fingerprint',p.fingerprint,'encrypted',p.encrypted,'revision',revision,
                'nativeV1',p.nativeV1 and '1' or '0')
            if p.confirmed then redis.call('HSET',tokenKey,'confirmed','1') end
            redis.call('PEXPIRE',tokenKey,ttl)
            redis.call('SET',reverse,owner,'PX',ttl)
            return {200,tostring(revision)}
        end
        if op == 'renew' then
            renewCredential()
            return {200, tostring(now+credentialLifetime)}
        end
        local raw = redis.call('GET', KEYS[2])
        local s = nil
        if raw then s = cjson.decode(raw) end
        if s and s.estado == 'ativa' and s.expiraEmMs <= now then
            removeIndex(s)
            s.estado = 'expirada'
            s.revisao = s.revisao+1
            redis.call('SET', KEYS[2], encode(s), 'PX', math.max(1, s.expiraEmMs+retention-now))
        end
        if op == 'end-warning-result' then
            local p = cjson.decode(ARGV[4])
            if s and s.sessaoId == p.sessaoId and s.avisoFim == p.reserva then
                s.avisoFim = p.estadoFinal
                redis.call('SET', KEYS[2], encode(s), 'PX',
                    math.max(1, s.expiraEmMs - now + retention))
            end
            return {200, ''}
        end
        if op == 'revoke' then
            dropPush()
            if s then removeIndex(s) end
            redis.call('DEL', KEYS[1], KEYS[2])
            return {204, ''}
        end
        if op == 'get' then return {200, s and encode(s) or ''} end
        if op == 'end' then
            if not s or s.sessaoId ~= ARGV[6] then return {204, ''} end
            if s.estado == 'ativa' then
                removeIndex(s)
                s.estado = 'encerrada'
                s.revisao = s.revisao+1
                redis.call('SET', KEYS[2], encode(s), 'PX', retention)
            end
            return {204, ''}
        end
        if op == 'extend' then
            -- Estende 30 min com teto total de 4h desde o inicio real.
            -- Assinado e idempotente pela janela do aviso: repetir o
            -- mesmo fim base devolve a sessao sem somar de novo; aviso
            -- de janela antiga nao estende sessao ja estendida.
            if not s or s.estado ~= 'ativa'
                or (extendSigned and s.sessaoId ~= ARGV[6]) then
                return {409, cjson.encode({codigo='sem_sessao_ativa',
                    motivo='Não há monitoramento ativo para estender.'})}
            end
            if extendSigned
                and tonumber(s.extensaoAssinadaBaseMs or 0) == tonumber(ARGV[13]) then
                return {200, encode(s)}
            end
            if extendSigned and s.expiraEmMs ~= tonumber(ARGV[13]) then
                return {409, cjson.encode({codigo='janela_extensao_invalida',
                    motivo='Este aviso de fim já foi usado ou a sessão já foi estendida.'})}
            end
            local teto = (s.inicioEmMs or s.criadaEmMs) + 14400000
            if s.expiraEmMs >= teto then
                return {409, cjson.encode({codigo='teto_extensao_atingido',
                    motivo='Limite total de 4 horas de monitoramento atingido.'})}
            end
            s.expiraEmMs = math.min(s.expiraEmMs + 1800000, teto)
            s.revisao = s.revisao + 1
            s.avisoFim = nil
            if extendSigned then s.extensaoAssinadaBaseMs = tonumber(ARGV[13]) end
            local encoded = encode(s)
            redis.call('SET', KEYS[2], encoded, 'PX', s.expiraEmMs - now + retention)
            local stop = stopKey(s.paradaId)
            redis.call('ZADD', stop, s.expiraEmMs, owner)
            redis.call('ZADD', KEYS[5], s.expiraEmMs, owner)
            local tail = redis.call('ZRANGE', stop, -1, -1, 'WITHSCORES')
            local maximum = tonumber(tail[2])
            redis.call('PEXPIREAT', stop, maximum + 60000)
            redis.call('ZADD', KEYS[3], maximum, s.paradaId)
            return {200, encoded}
        end
        if op == 'activate' then
            if s and s.estado == 'ativa' then
                -- A propria ocorrencia repetindo (commit perdido depois do
                -- Redis) recupera a sessao dela; qualquer outra sessao
                -- ativa recusa sem ser substituida.
                if scheduledActivate and s.sessaoId == ARGV[6] then
                    return finish(201, encode(s))
                end
                return finish(409, conflitoSessao(s))
            end
            redis.call('ZREMRANGEBYSCORE', KEYS[5], '-inf', now)
            if redis.call('ZCARD', KEYS[5]) >= tonumber(ARGV[9]) then return {429, 'limite_de_sessoes'} end
        elseif op == 'update' then
            if not s or s.estado ~= 'ativa' then return {409, 'sessao_nao_ativa'} end
            if s.sessaoId ~= ARGV[6] or s.revisao ~= tonumber(ARGV[5]) then
                return {409, 'revisao_desatualizada'}
            end
        else return {400, 'operacao_invalida'} end
        local config = cjson.decode(ARGV[4])
        local anterior = s
        if s then removeIndex(s) end
        local created, expires, revision = now, now+3600000, 1
        -- Sessao programada comeca quando ativa (antecipada: agora) e
        -- sempre termina no fim normal, ocorrencia + 1h.
        if scheduled then created, expires = math.min(now, tonumber(ARGV[10])), tonumber(ARGV[10])+3600000 end
        if op == 'update' then created, expires, revision = s.criadaEmMs, s.expiraEmMs, s.revisao+1 end
        -- Origem da sessao: manual, programada ou antecipada (ativou
        -- antes do horario da ocorrencia). Reconfigurar preserva origem,
        -- programacao, inicio e os marcadores de extensao e de aviso de
        -- fim; so a configuracao muda.
        local origem, programacaoId, inicio, ocorrenciaMs
        local avisoFim, extensaoAssinadaBase
        if op == 'update' then
            origem, programacaoId = anterior.origem, anterior.programacaoId
            inicio, ocorrenciaMs = anterior.inicioEmMs, anterior.ocorrenciaMs
            avisoFim = anterior.avisoFim
            extensaoAssinadaBase = anterior.extensaoAssinadaBaseMs
        elseif scheduledActivate then
            origem = now < tonumber(ARGV[10]) and 'antecipada' or 'programada'
            programacaoId = ARGV[12] ~= '' and ARGV[12] or nil
            inicio, ocorrenciaMs = now, tonumber(ARGV[10])
        else
            origem, inicio = ARGV[11], now
        end
        s = {sessaoId=ARGV[6], instalacaoId=owner, paradaId=config.paradaId,
             contextos=config.contextos, linhasSelecionadas=config.linhasSelecionadas,
             linhasPrioritarias=config.linhasPrioritarias, antecedenciaMinutos=config.antecedenciaMinutos,
             estado='ativa', criadaEmMs=created, expiraEmMs=expires, revisao=revision,
             origem=origem, programacaoId=programacaoId,
             inicioEmMs=inicio or created, ocorrenciaMs=ocorrenciaMs,
             avisoFim=avisoFim, extensaoAssinadaBaseMs=extensaoAssinadaBase}
        local encoded = encode(s)
        redis.call('SET', KEYS[2], encoded, 'PX', expires-now+retention)
        local stop = stopKey(s.paradaId)
        redis.call('ZREMRANGEBYSCORE', stop, '-inf', now)
        redis.call('ZADD', stop, expires, owner)
        redis.call('ZADD', KEYS[5], expires, owner)
        local tail = redis.call('ZRANGE', stop, -1, -1, 'WITHSCORES')
        local maximum = tonumber(tail[2])
        redis.call('PEXPIREAT', stop, maximum+60000)
        redis.call('ZADD', KEYS[3], maximum, s.paradaId)
        -- A cadência de limpeza é limitada; sessões vencidas jamais são elegíveis por score.
        local stale = redis.call('ZRANGEBYSCORE', KEYS[3], '-inf', now, 'LIMIT', 0, 100)
        for _,id in ipairs(stale) do redis.call('ZREM', KEYS[3], id) end
        if scheduledActivate then renewCredential() end
        return finish(op == 'activate' and 201 or 200, encoded)
        """;
}
