# Histórico

## 2026-12-19 — Fontes descontinuadas fora dos caminhos ligaveis

- Listagem oficial do data.rio: ativas em beta ITS Centralizada, GTFS-RT onibus e GTFS-RT BRT. SPPO Zirix, GPS BRT, Conecta, Sistema RIO e GPS SPPO antigo descontinuados.
- Fallback do GTFS-RT de onibus passa a ser a ITS Centralizada pelo wrapper existente. O fallback Zirix saiu.
- Resolver rejeita ZIRIX_DIRECT e BRT_CURRENT como primaria, fallback ou shadow. Defaults e appsettings apontam para GTFSRT_BUS e GTFSRT_BRT, shadows vazias.
- Adaptadores Zirix e BRT antigo fora do DI. Clientes legados ficam sem registro, so para testes e historico.
- Producao segue GTFSRT_BUS primario conforme o deploy. A hibrida ITS primaria com apoio GTFS continua opt-in pelo override documental.


## 2026-12-18 — Radar Programado: log das recusas do Antecipar

- Antecipar que nao ativa (pulada, cedo_demais, expirada, ocorrencia_invalida, credencial_invalida, sessao_ja_ativa) agora registra warning com programacao, ocorrencia e status; token assinado invalido registra warning sem o token. Antes a recusa so aparecia no app como falha generica de conexao e o servidor nao tinha a causa. Sem mudanca de contrato, migration ou variavel nova.

## 2026-12-17 — Radar Programado: confianca no aviso previo (backend)

- Pular ocorrencia exige `ocorrenciaUtc`: sem o campo, 400 `ocorrencia_obrigatoria` e nada e pulado. Antes o pulo sem corpo caia na proxima ocorrencia e repetir um pulo ja feito pulava a seguinte; com o campo, repetir segue idempotente. O app atual sempre manda o campo e o caminho assinado ja exigia.
- Status do enrollment (`GET /radar/instalacao/push`) ganha `tokenFingerprint` (SHA-256 do token registrado, vazio sem registro): o app compara com o hash do token atual na abertura e reconcilia enrollment divergente em vez de confiar no marcador local.
- Aviso previo com retry limitado dentro da janela de 30 minutos: ate 4 tentativas com espera de 1, 3 e 7 minutos em falha definitiva (sem token, bloqueado, recusado); falha ambigua, em que o provedor pode ter aceito, nao repete para nao duplicar. Estado na propria linha da ocorrencia (`aviso_previo_enviando:{n}:{claim}`, `aviso_previo_falha:{n}:{proxima}`, `aviso_previo` entregue), sem migration; executor e pular tratam `aviso_previo*` como nao final e silenciar durante o envio nao e sobrescrito.
- Ticket Expo do aviso (e dos demais envios para token do Radar) passa a ser guardado na mesma fila de receipts do Radar ativo: o worker de receipts existente consulta apos 15 minutos e `DeviceNotRegistered` remove o token morto se fingerprint e revisao ainda forem os mesmos. Token proprio de avisos segue sem receipt, por nao ter dono nessa fila.
- Sem migration nem variavel nova. Testes: pulo sem ocorrencia e retry/ambiguo em `RadarProgramacoesPostgresTests`, fingerprint em `RadarEnrollmentTests`, registro de receipt em `AvisosPushTests`. Build Release aprovado com os 6 avisos preexistentes; `dotnet test` nao conecta ao testhost neste ambiente, entao os testes ainda precisam rodar no CI/ambiente do desenvolvedor (PostgreSQL e Redis descartaveis).

## 2026-12-17 — Radar: remapeamento de contexto quando o padrao republica

- Contexto cuja versao do padrao operacional foi republicada nao derruba mais a programacao recorrente em erro permanente nem trava a edicao com 422: ao executar, antecipar, salvar ativa e ativar sessao manual, o contexto e remapeado para a versao atual do mesmo padrao operacional, conferindo linha, sentido, padrao e parada presente na nova versao. A configuracao remapeada e persistida na programacao no mesmo commit da execucao e ja volta remapeada na resposta do salvar.
- Sem equivalente seguro continua erro de verdade (422 `contexto_incompativel_ou_desatualizado`, programacao em `erro` na execucao): padrao sem versao atual, parada fora da nova versao ou identidade divergente entre contexto salvo e catalogo. Nunca remapeia para outro padrao operacional do mesmo sentido, porque variante e escolha do usuario; sentido trocado em silencio seria pior que o erro. Programacao ja em `erro` por republicacao antiga se recupera salvando ativa de novo, agora com remapeamento. Sem migration nem variavel nova.
- Testes: remapeamento, versao atual intacta, nova versao sem parada e sentido divergente em `RadarTests` (catalogo fake com versao atual configuravel); cenario Postgres/Redis de republicacao entre salvar e executar em `RadarProgramacoesPostgresTests`. Validacao da entrega no resumo do PR; `dotnet test` nao conecta ao testhost neste ambiente.

## 2026-12-17 — Radar Programado: botao Antecipar no aviso previo (backend)

- Novos `POST /radar/programacoes/{id}/antecipar-ocorrencia` (credencial da instalacao, corpo opcional com `ocorrenciaUtc`, para o toast em primeiro plano) e `POST /radar/programacoes/{id}/antecipar-ocorrencia-assinado` (token assinado proprio da acao antecipar, para o botao da notificacao com o processo morto). Janela: dos 30 min do aviso previo ate o fim normal. A sessao comeca na hora e termina no fim normal (inicio programado + 1h); so aquela ocorrencia muda, a proxima ja avanca e o executor nao reativa no horario original.
- Idempotente: repetir devolve `ja_ativada` com a mesma sessao e o mesmo fim, sem duplicar nem estender. Resposta 200 com `status` (`ativada`, `ja_ativada`, `sessao_ja_ativa`, `pulada`, `cedo_demais`, `expirada`, `ocorrencia_invalida`, `credencial_invalida`), `sessaoId`, `inicioUtc`, `fimUtc`, `pushDisponivel`, `estado` e `proximaExecucaoUtc`. Sessao manual ativa nunca e substituida e a ocorrencia nao e consumida nesse caso nem com credencial invalida: o executor tenta no horario original. 401 so token/credencial invalido, 404 programacao inexistente, 422 contexto invalido, 429/503 transitorios.
- Push do aviso previo ganha `anteciparToken` e `fimUtc` nos dados, mantendo `silenciarToken`, categoria `radar_aviso_previo`, canal e rotulo: token de silenciar nao antecipa e vice-versa (dominios HMAC separados, dominio do silenciar inalterado), app antigo ignora o campo novo e segue silenciando. Silenciar depois de antecipar encerra a sessao da ocorrencia. Store ganha operacao interna `scheduled-activate-early`; falha ao antecipar nao grava resultado da ocorrencia no Redis, sucesso grava para o executor recuperar a mesma sessao se o commit falhar. Sem migration nem variavel nova.
- Testes: separacao de escopo dos tokens em `RadarProgramacoesTests`; cenario Postgres/Redis em `RadarProgramacoesPostgresTests` (antecipar ate o fim normal, repeticao idempotente, executor nao reativa, silenciar encerra, cedo demais e sessao manual nao consomem) e payload do aviso com `anteciparToken`/`fimUtc`. Validacao da entrega no resumo do PR; `dotnet test` nao conecta ao testhost neste ambiente.

## 2026-12-17 — Reportes: limite antiabuso, dedupe de retry e teto do Discord

- `POST /reportes` ganha limite proprio por IP de 10/min (alem dos 600/min publicos; ajuste opcional `SEGURANCA__LIMITE_REPORTES_POR_MINUTO`, sem variavel obrigatoria nova), limite por instalacao no banco de 5/hora e 15/dia, e teto global de 30 disparos de notificacao por hora: acima do teto o reporte continua salvo e visivel no admin, so Discord e push dev nao disparam. Limites configuraveis na secao `Reportes` com padrao seguro, sem migration.
- Retry da fila do app nao duplica nem e punido: campo opcional `chaveIdempotencia` (UUID gerado uma vez por reporte guardado e repetido igual nas tentativas) reserva entrada no Redis por 7 dias e a repeticao devolve 200 com `duplicado: true` e o id original, sem novo disparo. App antigo sem chave cai no dedupe por conteudo (mesmo tipo/titulo/texto/contexto da mesma instalacao em 60 min). Dedupe roda antes do limite por instalacao.
- Limite responde 429 temporario com header `Retry-After`, `code: limite_reportes` e `retryAfterSeconds`, para a fila agendar nova tentativa em vez de descartar ou retentar sem parar; validacao continua 400 definitivo e reporte novo continua 201.
- Testes novos em `ReportesServiceTests` (chave invalida, retry devolvendo o original, janela do limite por instalacao, hash separando instalacoes). Validacao da entrega no resumo do PR; `dotnet test` nao conecta ao testhost neste ambiente.

## 2026-12-16 — Radar Programado: texto curto e um botao so no aviso previo

- O aviso previo trocou o titulo generico "Radar programado" e o corpo com instrucao ("\"Teste\" começa às 19:50. Toque para abrir ou silenciar dessa vez.") por titulo curto com nome e horario ("Teste · 19:50") e corpo curto ("Radar Programado começa em 30 min", com os minutos restantes de verdade se o worker atrasar), no espirito do titulo do Radar ativo ("Radar · parada") e da notificacao de alarme do Android. Nome padrao do app ("Radar 08:00") nao repete o horario: vira "Radar Programado · 08:00". Parada e linhas nao entram no texto porque a configuracao guarda so os GUIDs.
- O botao "Abrir" sai da categoria registrada no app: tocar na notificacao ja abre a lista do Radar Programado, e a unica acao fica "Silenciar dessa vez". Payload inalterado alem de titulo/mensagem (mesmos mode, categoryId, channelId e rotulo nos dados), entao app antigo mostra o texto novo com os dois botoes e backend antigo com app novo mostra o texto antigo com um botao so. Sem migration.
- Testes: texto em `RadarPushTextTests` (nome/horario, nome padrao, minutos limitados a janela), payload em `RadarProgramacoesPostgresTests` e exemplo atualizado em `AvisosPushTests`.

## 2026-12-16 — CI: folga maior nos timeouts do teste de polling do shadow

- `HistoricalEtaGtfsPollingTests.PollingContinuesWithIndependentShadow` falhava de forma intermitente com `TaskCanceledException`: os `WaitAsync` e o `Until` de 3s estouravam sob carga (reproduzido localmente em execuções repetidas da classe, inclusive na main, sem relação com os diffs dos PRs #123/#124). No CI as 38 classes offline rodam em paralelo, o que amplifica a disputa por CPU.
- Causa raiz provavel do resultado sumir: `HistoricalEtaShadow.Record` descartava o resultado se o lock do sink estivesse ocupado (`sink_contention_drop`), e o teste consulta `Results` em polling de 5ms, disputando o mesmo lock. O lock agora e aguardado (secao curta, purge + enqueue), sem descarte em contencao.
- Timeouts desse teste sobem de 3s para 15s. Sem mudança de produção nem de asserções; o teste continua falhando se o polling/shadow travar de verdade, só com folga para runner lento.

## 2026-12-16 — Radar: status do push expoe capability nativa

- `GET /radar/instalacao/push` passa a informar `nativeV1` (capability registrada no enrollment), sem expor token. Enrollment criado por build sem a notificacao nativa (ex.: dev client no mesmo pacote `.dev` do APK Radar standalone) mantinha o push legado de titulo/corpo mesmo depois de instalar o build com layout rico, porque o app so comparava o token. Com o campo, o app detecta a divergencia e refaz o enrollment uma vez. Sem migration; campo aditivo, clientes antigos ignoram.

## 2026-12-16 — Radar Programado: aviso previo somente com dados para os botoes aparecerem

- Causa de os botoes continuarem sem aparecer mesmo com canal e categoria registrados na abertura: o aviso previo ia com titulo/corpo na mensagem Expo, e nesse formato o FCM posta a notificacao direto na bandeja com o app em segundo plano, sem passar pelo servico do app nem pelo builder do expo-notifications, que e quem anexa as acoes da categoria. Icone e canal certos com botoes ausentes era exatamente esse caminho. O Radar ativo nao sofre disso porque o push nativo ja vai somente com dados.
- O aviso previo agora vai somente com dados e prioridade alta, no mesmo formato do push nativo do Radar: titulo, mensagem, `categoryId: radar_aviso_previo`, `channelId: radar-aviso-previo-v1` e rotulo viajam dentro dos dados, e o servico FCM do app reconstroi a mensagem para o expo-notifications montar a notificacao com "Silenciar dessa vez" e "Abrir". Sem migration.
- Ordem de publicacao: APK novo primeiro, backend depois. Com o backend novo e APK antigo o aviso em segundo plano nao e exibido (o toast com o app aberto e a ativacao da programacao seguem normais); com APK novo e backend antigo o aviso segue como hoje, sem botoes.
- Testes atualizados em `AvisosPushTests` (mensagem sem titulo/corpo/canal/categoria/rotulo, dados com titulo/categoria/canal/rotulo) e `RadarProgramacoesPostgresTests` (somente dados, prioridade alta e campos nos dados).

## 2026-12-16 — Radar Programado: notificacao do aviso previo com botoes

- Causa de a notificacao chegar sem botoes e sem o icone do app: o aviso previo era o unico push fora do padrao do Radar. A categoria de acoes era `radar-aviso-previo`, com hifens, e o expo-notifications nao casa categorias com `-` ou `:` no identificador, entao "Silenciar dessa vez" e "Abrir" nao apareciam; o push ia sem `channelId` (canal generico do Expo) e com prioridade normal, enquanto o Radar ativo e nativo (canal proprio, icone `ic_stat_noponto`, cor #FFC107, prioridade alta).
- O aviso previo agora envia `categoryId: radar_aviso_previo` (sem hifen; o `mode` nos dados continua `radar-aviso-previo`), `channelId: radar-aviso-previo-v1` e prioridade alta, pelo mesmo dispatcher de avisos. O app registra canal (importancia alta) e categoria na abertura e o plugin do expo-notifications ganhou icone e cor do NoPonto, valendo para todos os pushes do Expo. Sem migration. Requer APK novo (icone/cor sao nativos) aberto ao menos uma vez para registrar canal/categoria antes do proximo aviso.
- Testes atualizados em `AvisosPushTests` (categoryId/channelId/priority serializados) e `RadarProgramacoesPostgresTests` (categoria, canal e prioridade do aviso). Build conforme validacao da entrega; `dotnet test` nao conecta ao testhost neste ambiente.

## 2026-12-16 — Radar Programado: correcoes pre-release

- Worker processa ocorrencias vencidas antes dos avisos previos: aviso esperando o limite global de push nao atrasa mais a ativacao da sessao.
- Receipts de push nao queimam cota ociosa: a consulta so cobra quando ha receipt devido, e cobra 1 (uma requisicao ao provedor) em vez de MaxAttempts. Teto padrao de receipts pendentes sobe de 256 para 1024, para a vazao sustentada acompanhar a cota de 60/min.
- Executor nao incrementa mais a revisao da programacao a cada ocorrencia: revisao e da configuracao, entao editar/excluir com a lista aberta nao quebra mais com `revisao_desatualizada` depois que uma ocorrencia roda. A protecao contra edicao concorrente segue no servico, sob o mesmo lock por instalacao.
- Programacao de data unica cuja ocorrencia nao ativou (`credencial_invalida`, `sessao_ja_ativa` ou `perdida`) fica em estado `erro` visivel, nao `concluida`.
- Compose do repositorio alinhado com o servidor: Redis com `--appendonly yes` sem `--save`, e `APPVERSAO__*`, `REPORTES__DISCORDWEBHOOKURL` e `REPORTES__INSTALACOESDEV` declaradas com default vazio. Valores reais continuam so no servidor. Sem migration.
- Testes: novo cenario Redis de cota de receipts, revisao estavel apos execucao e data unica em erro atualizados. Build completo aprovado (6 avisos preexistentes); `dotnet test` nao conectou ao testhost neste ambiente, entao os testes ainda precisam rodar no CI/ambiente do desenvolvedor (PostgreSQL e Redis descartaveis).

## 2026-12-16 — Radar Programado: excluir ou pausar encerra a sessao da ocorrencia

- Excluir uma programacao cuja ocorrencia ja ativou a sessao de 1h agora encerra essa sessao na hora; antes ela seguia enviando push ate expirar mesmo sem a programacao existir. Pausar (`ativa=false`) faz o mesmo, pelo mesmo caminho.
- O encerramento usa o id deterministico da sessao da ultima ocorrencia (e o da ocorrencia vencida ainda nao registrada, se o executor falhou entre ativar no Redis e commitar no Postgres) via `IRadarService.EncerrarAsync`: o store so encerra se a sessao corrente tiver exatamente esse id, entao sessao manual ou de outra programacao nao e afetada.
- O encerramento roda depois do commit da exclusao/pausa e falha nele nao desfaz nem bloqueia a operacao (loga aviso; no pior caso a sessao expira sozinha em ate 1h). Sem migration.
- Testes novos em `RadarProgramacoesPostgresTests`: excluir encerra a propria sessao e nao afeta outra programacao, excluir nao encerra sessao manual, pausar encerra a propria sessao. Build aprovado (6 avisos preexistentes); `dotnet test` nao conectou ao testhost neste ambiente, entao os testes ainda precisam rodar no CI/ambiente do desenvolvedor (requerem PostgreSQL e Redis descartaveis).

## 2026-12-16 — Radar Programado: aviso previo e silenciar ocorrencia

- Trinta minutos antes de uma ocorrencia ativa, o worker envia push de aviso previo (mode `radar-aviso-previo`, com programacaoId, nome, hora local e ocorrencia) para o token do Radar da instalacao, reaproveitando gateway Expo, `push:halt` e o limite global compartilhado; o push expira no inicio da ocorrencia e usa rotulo proprio por programacao.
- Sem migration: a marca idempotente do aviso e do pular reutiliza a linha da ocorrencia em `RadarProgramacaoExecucoes` (resultado `aviso_previo`/`pulada`), que o executor atualiza com o resultado final. Restart do worker nao duplica o aviso; ocorrencia pulada nao recebe aviso.
- O push do aviso previo leva `categoryId: radar-aviso-previo`, a categoria de acoes que o app registra no expo-notifications, para os botoes "Silenciar dessa vez" e "Abrir" aparecerem na notificacao; o dispatcher de avisos e a mensagem Expo ganharam a categoria opcional reutilizavel, omitida nos demais envios.
- Novo `POST /radar/programacoes/{id}/pular-ocorrencia` (mesma autenticacao das programacoes, corpo opcional com `ocorrenciaUtc`): silencia so a proxima ocorrencia, de forma idempotente; o executor nao ativa a sessao nela, registra `pulada` e reagenda a seguinte. Programacao pausada ou ocorrencia ja editada/comecada responde `pulada: false` sem pular outra; inexistente responde 404.

## 2026-12-16 — Radar Programado: resiliencia a expiracao e restart do Redis

- Token de push do Radar passa de 24h para 90 dias de TTL (igual ao token de Avisos), limitado pela validade da credencial da instalacao; renovar a credencial e usar o token num envio (claim do dispatch) renovam o prazo. Quem so tem programacao e nao abre o app nao perde mais o push em silencio apos um dia.
- Falha de push deixa rastro: ocorrencia ativada sem token registrado grava resultado `ativada_sem_push` (antes mascarava como `ativada`) e loga aviso uma vez por ocorrencia; descarte sem snapshot no coordinator/dispatch loga em Debug para nao inundar o log a cada ciclo. Consulta interna `scheduled-push-status` no store, sem credencial e sem endpoint novo.
- Credencial invalida na ativacao nao suspende mais a programacao: era o que matava programacoes diarias quando o Redis sem persistencia reiniciava e perdia a instalacao (estado `erro` permanente). Agora registra `credencial_invalida`, mantem `ativa`, reagenda a proxima ocorrencia e volta a funcionar quando o app revalidar; contexto invalido (400/422) continua suspendendo. Sem migration.

## 2026-12-16 — Reportes: pacote de diagnostico

- Reporte ganha diagnostico opcional em colunas separadas: bateria percentual/carregando/modo economia, tipo de rede, ultima funcionalidade, fluxo de logs (ate 4000), permissao de notificacao, tema, escala da fonte e tamanho da tela; aceitos e validados no `POST /reportes` e expostos no admin.
- A migration ainda nao aplicada `20261216030000_ReportesAparelho` foi ampliada para criar aparelho, sistema e todo o diagnostico de uma vez, com designer e snapshot atualizados; aplicacao manual em producao continua necessaria antes do deploy.
- Discord recebe somente o resumo: tipo, titulo, descricao, versao do app, aparelho, sistema e rede. Bateria e demais campos de diagnostico ficam apenas no admin.

## 2026-12-15 — Reportes: aparelho, sistema e embed do Discord

- Reporte ganha `ModeloAparelho` (ate 80) e `VersaoSistema` (ate 40) opcionais, aceitos no `POST /reportes`, expostos no admin e persistidos pela migration `20261216030000_ReportesAparelho` (aplicacao manual em producao, como as anteriores).
- Embed do Discord reorganizado: prefixo por tipo no autor, titulo do reporte como titulo, descricao no corpo do embed e campos inline de versao do app, plataforma, contexto, aparelho e sistema; rodape com ID curto. Cor por tipo, mencoes desativadas e truncamentos seguros mantidos.

## 2026-12-15 — Reportes: aviso no Discord via webhook

- Reporte novo tambem avisa um canal do Discord por webhook (`Reportes:DiscordWebhookUrl`, env `REPORTES__DISCORDWEBHOOKURL`), alem do log estruturado e do push as instalacoes dev; sem URL configurada, nada muda.
- Mensagem e um embed com titulo e cor por tipo (problema vermelho, sugestao amarelo, outro cinza), campos de titulo, descricao truncada, versao do app, plataforma e contexto, rodape com o ID do reporte e horario; mencoes desativadas para o texto do usuario nao pingar o canal.
- A URL do webhook e segredo: fica so em variavel de ambiente no servidor, o cliente HTTP nao registra logs e as falhas sao logadas sem a URL nem a excecao; falha no Discord nao bloqueia nem desfaz o reporte.
- Para ativar no servidor: definir a variavel no `.env`, injetar no `ci-active.json` e recriar a API, como nas variaveis anteriores.

## 2026-12-15 — Reportes: instalacao, resposta e aviso aos devs

- Reporte aceita `instalacaoId` opcional (UUID gerado pelo app, validado); `POST /avisos/dispositivo` aceita o mesmo campo e vincula token e instalacao no Redis (`noponto:avisos:v1:instalacao:*`, TTL de 90 dias).
- `POST /admin/reportes/{id}/responder` envia push direcionado (mode `reporte-resposta`) so para a instalacao do reporte, registra `Resposta`/`RespondidoEm` e marca `resolvido`; sem instalacao ou sem token responde 409.
- Reporte novo avisa os desenvolvedores por push (mode `reporte-novo`) nas instalacoes de `Reportes:InstalacoesDev` (env `REPORTES__INSTALACOESDEV`, UUIDs separados por virgula), alem do log estruturado; sem configuracao, nada muda.
- Migration `20261216020000_ReportesInstalacao`; em producao a aplicacao e manual antes do deploy, como nas anteriores.

## 2026-12-15 — Reportes: tipo e titulo, sem contato

- Reporte ganha `Tipo` (`problema`/`sugestao`/`outro`, padrao `problema` quando ausente) e `Titulo` obrigatorio ate 120 caracteres; `Texto` segue como descricao obrigatoria ate 1000.
- Campo `Contato` removido do contrato, da entidade e da tabela: dado sensivel que o projeto decidiu nao coletar.
- `GET /admin/reportes` aceita filtro opcional `tipo`, alem do filtro `estado` existente.
- Migration `20261216010000_ReportesTipoTitulo`; em producao a aplicacao e manual antes do deploy, como nas anteriores.

## 2026-12-15 — Reportes de problema (fatia 3)

- `POST /reportes` publico recebe reporte do usuario (texto obrigatorio ate 1000 caracteres, contato/contexto opcionais com limite, versaoApp/plataforma automaticos) e responde 201 com o id; estado inicial `novo`.
- Gestao na secao admin do Swagger: `GET /admin/reportes` paginado (`pagina`/`tamanho`, total em `X-Total-Count`, filtro opcional `estado`), `PATCH /admin/reportes/{id}` para `novo`/`lido`/`resolvido` e `DELETE /admin/reportes/{id}`.
- Tabela `Reportes` com migration `20261215210000_Reportes`; em producao a migration e manual (a API bloqueia startup com migration pendente).
- Notificacao aos desenvolvedores: ponto de extensao `INotificadorReportes`; a implementacao atual escreve log estruturado em nivel de aviso, sem canal externo configurado.

## 2026-12-15 — Avisos: enrollment proprio de dispositivo

- `POST /avisos/dispositivo` publico registra o token Expo do aparelho para push de avisos, independente do Radar; `DELETE /avisos/dispositivo` remove. Corpo: `token`, `plataforma`, `versaoApp`.
- Tokens proprios ficam no Redis em `noponto:avisos:v1:token:{fingerprint}`, protegidos com o mesmo protetor do Radar, TTL de 90 dias renovado a cada registro.
- O dispatcher de push de avisos envia para tokens proprios + tokens do Radar, deduplicando por fingerprint; token proprio vale no modo publico/sandbox da politica de push.
- Validacao de formato do token igual a do Radar; token invalido retorna 400.

## 2026-12-15 — Avisos: disparo de push (fatia 2b)

- `enviarPush=true` no `POST /admin/avisos` dispara push real para os tokens confirmados registrados pelo enrollment do Radar, reaproveitando gateway Expo, politica, protecao de token e as travas compartilhadas (pausa por credenciais e limite global por minuto). Falha de push nao falha a criacao; a resposta traz `pushEnviado`, `pushDestinatarios` e `pushStatus`.
- Novo `POST /admin/avisos/anunciar-atualizacao` (secao admin): anuncia a versao de `AppVersao` sem criar aviso; sem versao configurada, 400.
- Mensagem de aviso usa canal padrao do Expo e rotulo proprio (`noponto-aviso`), sem colapsar com o Radar; dados levam `mode`, `url` e identificacao do aviso/versao.
- Tokens so existem para instalacoes que fizeram enrollment do Radar e valem ate 24h apos o ultimo refresh; aparelho sem enrollment nao recebe push de aviso.
- Validacao: build completo aprovado (6 avisos preexistentes); 7 testes novos com gateway falso executados em harness temporario, todos aprovados (`dotnet test` nao conecta ao testhost neste ambiente).

## 2026-12-15 — Avisos: persistencia e administracao (fatia 2a)

- Entidade `Aviso` no Postgres com migration `20261215190000_Avisos` (nao aplicada em producao por este agente).
- `GET /avisos` une avisos vigentes do banco com os de configuracao.
- Administracao em `/admin/avisos` (secao admin do Swagger, protegida pela chave): POST criar, GET listar todos, DELETE remover.
- `enviarPush` no POST apenas registra a intencao em log e na resposta; o disparo real e a fatia 2b.

## 2026-12-15 — Avisos e versao do app (backend, fatia 1)

- Novos endpoints publicos `GET /app/versao` e `GET /avisos`, sem banco novo: dados vem da configuracao (`AppVersao` e lista `Avisos`), com padroes vazios seguros.
- Versao configuravel por `APPVERSAO__VERSAORECENTE`, `APPVERSAO__VERSAOMINIMASUPORTADA` e `APPVERSAO__URLATUALIZACAO`; avisos fora da janela de validade nao sao entregues.
- Push e reporte de problema ficam para as fatias seguintes.


## 2026-12-15 — Segurança: endurecimento

- Teto global de 60/min nas rotas administrativas, alem do limite por IP (`SEGURANCA__LIMITE_ADMIN_GLOBAL_POR_MINUTO`).
- Removidos o mount do socket do Docker e os endpoints de containers do admin, que ja estavam quebrados sem o cliente docker registrado; metricas do sistema permanecem.
- Postgres e Redis publicados apenas em 127.0.0.1 no compose.
- CORS: sem origens configuradas nenhum CORS e liberado, e curinga nunca combina com credenciais; o website declara a origem em `CORS__ORIGINS__0`.
- Cabecalhos de seguranca basicos, alerta em log apos 10 falhas de chave por minuto e Dependabot semanal (NuGet e Actions).
- Para aplicar no servidor: o deploy preserva o ambiente e os mounts do container atual, entao remover o socket e bindar as portas exige recriar a stack a partir do compose atualizado uma vez, com backup da configuracao ativa.

## 2026-12-15 — Segurança: variáveis no servidor

- `SEGURANCA__CHAVE_ADMIN` e `SEGURANCA__CONFIAR_PROXY` definidas no `.env` do servidor e encaminhadas no compose base de produção (`/opt/stacks/noponto/docker-compose.yml`), que o deploy usa em vez do compose do repositório. Este commit dispara o redeploy que recria o container com as variáveis.

## 2026-12-15 — Segurança: chave de admin e rate limiting

- Rotas administrativas (`/admin/*` e escritas de tarifas, formas de pagamento e POIs) exigem o header `X-Admin-Key`, comparado em tempo constante com `Seguranca:ChaveAdmin` (variável `SEGURANCA__CHAVE_ADMIN`, mínimo de 32 caracteres). Sem chave configurada, respondem 503 (falha fechada); chave ausente ou inválida, 401. Tentativas e acessos administrativos são registrados em log com método, rota e IP.
- Rate limiting por IP: 30/min nas rotas administrativas e 600/min nas públicas (configurável em `Seguranca:LimiteAdminPorMinuto` e `Seguranca:LimitePublicoPorMinuto`), com 429 e `Retry-After`; `/health` sem limite. Atrás de túnel/proxy, `SEGURANCA__CONFIAR_PROXY=true` faz o IP real vir de `X-Forwarded-For`.
- Leitura pública e escrita do app (Radar, com token próprio de instalação) sem mudança de comportamento.
- Validação: build completo aprovado (6 avisos preexistentes); 13 cenários do middleware executados em harness temporário com os fontes reais, todos aprovados. `dotnet test` não conectou ao testhost neste ambiente, então os testes xUnit novos (`ChaveAdminMiddlewareTests`) ainda precisam rodar no CI/ambiente do desenvolvedor. Nenhum `.env`, Docker ou produção alterados; para ativar, definir `SEGURANCA__CHAVE_ADMIN` no servidor antes do deploy.

## 2026-11-15

- URLs de ITS, GTFS-RT ônibus/BRT e Expo Push configuráveis pelo .NET, com validação HTTP(S) e fallback para os endereços existentes. Trens RJ reutiliza `TremRealtime:BaseUrl`.
- Compose versionado encaminha as cinco URLs sem alterar fontes, limites, timeouts ou mecanismo de deploy. Nenhum `.env` foi editado.
- Validação: 43 testes xUnit direcionados em projeto temporário com os fontes reais; renderização do Compose e comparação dos valores anteriores aprovadas. Build completo e integrações externas não executados.

Históricos anteriores foram centralizados no repositório `noponto-docs` durante a limpeza documental.

- Promoção controlada das cinco URLs do `.env` para uma nova composição congelada: simulação sem escrita, aplicação explícita na mesma imagem, backup privado e rollback automático/manual. CI existente preservado; Radar aceita a URL já promovida sem permitir editá-la pelo overlay de Radar. Nenhum arquivo de produção ou `.env` foi alterado durante a implementação.
- Validação da promoção: 22 testes novos e 10 regressões de Radar/CI aprovados com fakes; preflight real de leitura aprovado, conferindo integridade dos arquivos protegidos e do container. Aplicação e rollback reais não executados.


## 2026-11-15 — Etapa 1: validade física explícita de ETA

- Eventos físicos/híbridos publicam PredictionValidUntilUtc ancorado no TimestampGps + PhysicalEta.MaxAgeSeconds; refresh e substituição híbrida preservam o instante. Campo opcional aditivo, sem mudar algoritmos, programação ou ferrovia.
- RadarSelector remoto limita conteúdo também pela expiração publicada. Testes focados de ETA físico, endpoint híbrido e Radar; sem produção/deploy. Dependência: frontend novo deve consumir o campo antes de alterar a configuração temporal.


## 2026-11-16 — ETA rodoviário operacional mínimo

- EventosParadaService usa OperationalRoadEta singleton limitado a 2.000 referências. Mediana das velocidades de progresso entre fixes distintos (até seis pontos/120 s); referência inicial PhysicalEta:OperationalReferenceKmh=20 (validada entre 5 e 30). Preserva geometria/identidade/ocorrência, gates causais e MaxAgeSeconds existentes. Velocidades observadas abaixo de 5 limitam a referência; zero ou ausência de avanço não recebem ETA otimista.
- Suavização do horário absoluto por fix distinto: peso 25% longe e 75% até 500 m, variação limitada a 60 s. Replay não renova previsão nem validade. Falha excepcional do resolvedor pode reutilizar somente distância já validada do mesmo fix/progresso/próxima ocorrência; rejeição SQL, fix novo, referência vencida ou incompatível continuam indisponíveis. Sem alteração do pipeline GPS, frontend ou ferrovia. Publicação híbrida não sobrescreve o novo estimador neste endpoint; shadow permanece.
- Compilação e 49 testes direcionados aprovados (quatro novos cenários); seis avisos preexistentes. Primeira rodada: 48/49, corrigida tolerância de arredondamento da asserção e acrescentada regressão de replay sem avanço; rodada final 49/49. git diff --check limpo.
- Deploy bloqueado pelo workflow existente: build/publicação/deploy somente em push na main, sem workflow_dispatch de branch. Rollback documentado em .deploy/deploy-api.sh (imagem anterior local, snapshots e health check), não exercitado. Sem push, merge, Docker, banco ou produção. Detalhes em noponto-docs/00-auditoria/2026-11-16/eta-operacional-minimo.md.


## 2026-11-16 - Radar 8: estabilidade do ETA operacional

- Mediana de progresso com dois intervalos validos nao e limitada por leitura instantanea lenta; suavizacao permanece ativa com avanco, inclusive abaixo de 5 km/h. Sem avanco continua indisponivel.
- Distancia ausente conserva somente historico compativel e fisicamente valido, sem publicar ETA nessa resposta nem renovar TTL. Expiracao, regressao e proxima ocorrencia incompativel descartam referencia.
- Validade mantida em 90 s: override/preflight fixam esse valor e PhysicalEta participa do polling GPS; ajuste isolado para 120 s nao foi realizado.
- Compilacao e 53 testes direcionados aprovados (quatro casos novos); seis avisos preexistentes, diff check limpo. Regressao sintetica reproduziu salto de 1033 s por velocidade lenta e 2364 s apos perda de historico, antes da correcao. Sem frontend ou mudanca de geometria/GPS.

## 2026-11-16 - Semi-Rotinas: schema inicial (incompleto)
- Migration aditiva RadarProgramacoes e RadarProgramacaoExecucoes, com indices por instalacao/vencimento e identidade unica da ocorrencia. Nao aplicada. Backend ainda sem CRUD/worker/mapeamento EF; nao publicar esta etapa isoladamente.
- Compilacao bloqueada pelo ambiente: approval required by policy, AskForApproval Never. Sem testes ou alteracoes em producao.

## 2026-11-16 - Semi-Rotinas v1: gerenciamento e execucao

- CRUD REST em /radar/programacoes autenticado pela instalacao, configuracao validada no catalogo existente, revisao otimista, pausa e exclusao. Limite de 20 programacoes; janelas de uma hora sem sobreposicao, serializadas por advisory lock transacional inclusive na primeira inclusao.
- Worker reutiliza sessoes, indices e push do Radar. Identidade estavel por ocorrencia e resultado atomico no Redis evitam duplicacao apos falha antes do commit PostgreSQL. Sessao manual tem precedencia; ocorrencias vencidas nao geram backlog; falhas transitorias permanecem pendentes; revogacao e contexto invalido suspendem a programacao.
- Migration inicial completada com designer, snapshot, constraints e nomes de indices/chaves alinhados ao EF. Rollback preserva as tabelas aditivas. Fusos IANA e horario de verao mantidos; conflitos recorrentes reservam conservadoramente combinacoes futuras de offsets.
- Validacao: build aprovado, 66 testes focados aprovados com PostgreSQL/Redis locais. Rodada ampliada final: 258/259; unico erro em teste preexistente de TTL (45,037 s para teto de 45 s), em revalidacao. Harness DI de push atualizado para o novo DbContext; snapshot sem mudancas pendentes. Deploy ainda pendente.

- Validacao final desta etapa: 259/259 testes Radar aprovados no Linux, sem ignorados, incluindo PostgreSQL e Redis descartaveis; diferencas de relogio Windows/Linux e contador acumulado explicam falhas das repeticoes anteriores. Publicacao depende de validacao na main e migration antes da imagem.

## 2026-11-16 - Semi-Rotinas v1: validacao para producao

- Main integra exclusivamente os commits de calendario, schema e implementacao das Semi-Rotinas. Build Release completo aprovado (seis avisos preexistentes), 258/258 testes Radar aprovados no Linux, sem ignorados, com PostgreSQL e Redis reais descartaveis; snapshot EF sem diferencas pendentes.
- SQL idempotente validado em duas aplicacoes locais. Migration 20261116180000_RadarProgramacoes aplicada manualmente em producao antes da troca de imagem, sob lock de deploy e com backup privado do schema. As 24 migrations anteriores foram preservadas; tabelas novas vazias e API anterior saudavel apos a aplicacao.
- Publicacao segue o workflow existente da main; nenhum frontend, segredo, Compose ou configuracao de producao alterado nesta implementacao. Smoke posterior e identidade da imagem serao conferidos no workflow/servidor.

## 2026-12-16 - Aviso previo: silenciar assinado com processo morto (backend)

- O push do aviso previo passa a carregar `silenciarToken`: token HMAC de escopo unico (instalacao, programacao e ocorrencia fixas, validade ate 1h apos o inicio), assinado com subchave derivada da chave protegida existente do Radar, sem nova variavel de ambiente nem exposicao da credencial da instalacao.
- Novo `POST /radar/programacoes/{id}/pular-ocorrencia-assinado` com o mesmo gate/rate limit do controller: verifica assinatura e validade e reusa o nucleo idempotente de pulo; repetir nao pula a ocorrencia seguinte e token adulterado/expirado retorna 401 generico. Se a sessao da ocorrencia ja estiver ativa, encerra somente ela via operacao interna `scheduled-end` do store, no mesmo padrao das operacoes `scheduled-*` existentes.
- Compatibilidade: app antigo ignora o campo novo; o caminho com credencial nao muda. Sem migration, Docker ou producao nesta etapa; deploy do backend deve preceder o APK com receiver nativo.
- Testes: unidade do token (escopo, expiracao, adulteracao, outra chave) e integracao Postgres/Redis do aviso usando o token do payload. Compilacao/testes nao executados neste ambiente (sem SDK .NET); validar no CI.

## 2026-12-16 - Radar Programado: credencial renovada no uso programado

- Ativacao programada bem-sucedida renova a credencial da instalacao por 180 dias e o token de push por ate 90 dias, reusando a mesma rotina Lua da renovacao manual. Programacao diaria nao morre mais so porque o usuario nao abre o app; credencial ja vencida continua invalida e exige revalidacao no app.
- Sem migration, variavel nova ou mudanca de contrato. Build aprovado com seis avisos preexistentes; testes de integracao Redis nao executados neste ambiente, validar no CI.

## 2026-12-16 - Radar Programado: pausar sem contexto valido e token renovado na abertura

- Salvar com `Ativa=false` nao valida mais o contexto operacional: dado republicado nao impede desligar a programacao; ativar continua validando.
- Consulta autenticada de status do push estende o TTL do token por ate 90 dias, e `ativada_sem_push` passa a exigir token registrado e com posse confirmada.
- Sem migration ou variavel nova. Build validado no CI.

## 2026-12-19 - Parar radar pela notificacao encerra a sessao no backend

- O push nativo do Radar ativo passa a carregar `pararToken`: token HMAC de escopo unico (instalacao e sessao fixas, validade ate o fim da sessao), mesmo padrao do silenciar/antecipar, com dominio proprio. App antigo ignora o campo novo.
- Novo `POST /radar/sessao/{sessaoId}/parar-assinado` com o mesmo gate/rate limit do controller: verifica assinatura e validade e encerra somente a sessao de id exato da instalacao dona, reusando a operacao interna `scheduled-end`; token adulterado, de outra sessao ou expirado retorna 401 generico, e repetir e idempotente.
- Sem migration, variavel nova ou mudanca no caminho com credencial. Build aprovado com seis avisos preexistentes; teste de unidade do token adicionado, execucao da suite nao rodada neste ambiente, validar no CI. Deploy do backend deve preceder o APK com o receiver chamando a rota.

## 2026-12-19 - Deploy da main mescla o .env do servidor na API

- O deploy da main preservava a configuracao congelada inteira, entao variavel nova ou alterada no `.env` do servidor so entrava com injecao manual no `ci-active.json`. Agora o executor do CI le `/opt/stacks/noponto/.env` (atribuicoes literais, sem executar nem interpolar) e mescla na API somente chave de configuracao com `__` ou ja presente no ambiente, adicionando e alterando, nunca apagando; mounts, portas e o resto da configuracao congelada nao mudam, e o rollback restaura imagem e ambiente anteriores a mesclagem.
- Ficam fora as portas publicadas dos servicos vizinhos (`POSTGRES_PORT`, `REDIS_PORT` e limites do Redis), a identidade do runtime (`ASPNETCORE_ENVIRONMENT`, `ASPNETCORE_URLS`, `PATH`, `HOME`) e os prefixos com release propria (`Radar__`, exceto `Radar__Push__BaseUrl`, `PhysicalEta__`, `HistoricalEtaShadow__`). Valor vazio nao apaga valor congelado e valor novo ou alterado com `$` aborta o deploy antes de qualquer troca, porque o Compose interpolaria. O log do deploy lista os nomes das chaves aplicadas, nunca os valores; sem o arquivo, a configuracao congelada e mantida com aviso no log.
- Sem mudanca no workflow: a mesclagem mora no executor versionado que o job de deploy ja chama via SSH. Testes do `.deploy` aprovados (76, um ignorado), incluindo mesclagem, exclusoes, aborto com `$`, preflight somente leitura e rollback do ambiente.

## 2026-12-19 - Radar com sessao unica: espera, estado, edicao e extensao

- Um monitoramento ativo por instalacao, sem substituicao: a segunda ativacao manual recusa com `sessao_ja_ativa`, motivo legivel e a sessao ativa identificada (id, origem manual/programada/antecipada, programacao, inicio e fim). A sessao passa a guardar origem, programacao e inicio real no Redis; sessao antiga sem esses campos vale como manual. Reconfigurar preserva origem, inicio e fim.
- Ocorrencia programada que encontra a sessao ocupada aguarda dentro da janela de validade (`Radar__JanelaValidadeOcorrenciaMinutos`, padrao 15, na allowlist do deploy) e ativa quando liberar, com o fim original; nao inicia com menos de 5 min restantes. Falha transitoria e credencial invalida repetem com backoff (1, 2, 4, 8 min) dentro da janela; falha definitiva nao repete e suspende a programacao. O estado da espera e do retry vive na linha de execucao existente, sem migration, e so o sucesso da ocorrencia fica guardado no Redis, entao repetir nao inicia duas vezes. Execucoes tem retencao de 90 dias, limpa na finalizacao da propria programacao e em lote global a cada 6 horas.
- O DTO da programacao ganha `estadoOcorrencia` (agendada, aguardando, executando, concluida, falhou, nao_executada, cancelada ou null), `motivoOcorrencia` legivel e `fimOcorrenciaUtc` quando aguardando ou executando, derivados da sessao ativa e da linha da ocorrencia. A sessao ganha `origem`, `programacaoId`, `inicioUtc` e `fimUtc`, so com campos novos.
- `POST /radar/sessao/estender` soma 30 min com teto total de 4h desde o inicio, recusando com motivo sem sessao ou com o teto atingido; o push seguinte carrega token de parar valido ate o novo fim. Aviso 10 min antes do fim, uma vez por fim vigente com retry limitado, em push somente dados com `tipo: radar_fim_proximo`, `sessaoId`, `fimUtc`, token assinado de estender e token de parar; `POST /radar/sessao/{id}/estender-assinado` e idempotente pela janela do aviso.
- Editar programacao durante a sessao originada dela aplica a configuracao compativel na sessao corrente preservando o fim, sem tocar sessao de outra origem; mudanca estrutural (parada ou linhas) sem `confirmarEstrutural` vale so para as proximas ocorrencias. A resposta indica `aplicouNaSessaoAtiva` e `estrutural`. Editar sem mudar a agenda nao perde ocorrencia vencida aguardando.
- Sem migration nem mudanca em workflow. Build da solucao aprovado com seis avisos preexistentes; testes de unidade e de integracao (Postgres/Redis descartaveis) adicionados e atualizados para a nova semantica, execucao da suite .NET nao concluida neste ambiente por timeout de conexao do testhost, validar no CI. Testes do `.deploy` do Radar aprovados.

## 2026-12-19 - GTFS-RT de onibus: orcamentos por fase, fallback Zirix e health do trem

- A aquisicao GTFS-RT deixa de usar um orcamento unico de 15 s para gate, HTTP, crosswalk e pos-processamento. Cada tentativa HTTP tem 20 s, o ciclo de aquisicao com uma repeticao curta para falha transitoria tem 30 s, o pos-HTTP tem 8 s e a espera no gate tem 5 s, todos configuraveis em `GtfsRealtimeGps`. O log de aquisicao passa a trazer `gate_ms`, `headers_ms`, `body_ms`, `parse_ms`, `attempts`, `bytes` e `http_status`; o log de promocao traz `crosswalk_ms` e `processing_ms`. Falha de gate, HTTP, crosswalk e pos-processamento tem motivo proprio.
- O health `gtfsRt` so registra sucesso depois do crosswalk e do mapeamento; download bom com crosswalk indisponivel ou lento registra falha, sem sucesso falso. O crosswalk rota-linha ganha cache em memoria: mapping positivo por 10 min, ausencia por 1 min, teto de 10 mil rotas, somente misses consultam o banco e rota ambigua continua guardando todos os mappings.
- Fallback explicito novo: `GpsSources__BusPrimarySource=GTFSRT_BUS` com `GpsSources__BusFallbackSource=ZIRIX_DIRECT` usa o wrapper existente em janela de 60 s, com dedupe por veiculo, sonda de recuperacao a cada 60 s, timeout de fallback de 20 s e health de onibus degradado com `fallback_active` enquanto estiver ativo. Sem a variavel, nada muda. O default de `GPS__API__BASE_URL` sai do endpoint descontinuado `gps/sppo` para `sppo/zirix/gps`, e o cliente ITS passa a pedir descompressao GZip/Deflate/Brotli.
- `/health/fontes` ganha `sources.trem`: consultas de proximos trens e planejamento registram sucesso ou falha do provedor, orcamento local e recurso desligado nao contam como queda, sem telemetria fica `unknown`, sucesso antigo nao vira queda sem tentativa nova e tres falhas seguidas marcam `unavailable`. Sem migration.
- Build Release aprovado com seis avisos preexistentes. Testes novos de repeticao transitoria, health apos crosswalk, cache do crosswalk, fallback GTFS-Zirix e health do trem compilam; a execucao da suite .NET neste ambiente abortou na conexao com o testhost apos 90 s, validar no CI.

## 2026-12-19 - CI offline destravado apos orcamentos GTFS e fontes descontinuadas

- A repeticao curta de falha transitoria esperava no relogio injetado; fixtures com relogio falso que nao avanca sozinho travavam a suite offline ate o timeout do job, e as sequencias de cadencia/outage passaram a contar uma requisicao a mais por ciclo. `GtfsRealtimeGps__MaxAcquisitionAttempts` (padrao 2, valido 1 ou 2) permite desligar a repeticao; as fixtures de cadencia, outage e fallback usam 1 e a repeticao continua coberta nos testes dedicados. 429 sem `Retry-After` nao repete mais dentro do ciclo.
- Fixture de outage passa a compartilhar a mesma configuracao entre cliente e fonte, como em producao; timeout de tentativa registra `timeout` e o de crosswalk `crosswalk_timeout`, sem o orcamento externo unico anterior. Helpers de fallback declaram o timeout de 10 s que os testes avancam no relogio, sem depender do padrao de 20 s.
- Testes que ainda configuravam Zirix/BRT descontinuados ou os padroes antigos do resolver foram removidos quando duplicavam a cobertura snapshot GTFS/ITS ou atualizados para os padroes GTFS e shadows vazias. Sem mudanca em workflow, migration ou contrato.

## 2026-12-19 - Rerun do deploy reaplica o ambiente e remove variavel descontinuada

- A sequencia do deploy e o `run_id` do workflow, entao rerun mantem o mesmo valor e a assertion de sequencia maior recusava reaplicar o `.env` do servidor na mesma release. Agora sequencia igual so passa sendo a mesma release ja aplicada (commit e digest iguais aos do metadata), reaplicando o ambiente; sequencia menor, ou igual com outra release, continua recusada.
- Apagar `GPS__API__BASE_URL` do `.env` nao removia a copia congelada na configuracao ativa. O executor remove essa variavel da fonte descontinuada no deploy e ela nao volta pelo `.env`; o rollback restaura o ambiente anterior inteiro. Sem mudanca em workflow. Testes do `.deploy` aprovados (80, um ignorado).

## 2026-12-20 - Shadow do ETA atual com agregados e teto

- Nova secao `EtaShadow`, desligada por padrao e com validacao que desliga a coleta sem derrubar a API. Amostragem deterministica por veiculo: linhas de maior massa historica (621, 862, 371, 622, 852, 866, 863, SP805, 652, 872) mais 838, 855 e 884 sempre amostradas; demais linhas com amostra deterministica de 10% dos veiculos. Pendentes limitados em memoria (2000), captura no maximo uma vez por minuto por veiculo e parada.
- A captura le o numero final exibido na folha de chegadas e no Radar, depois da suavizacao, sem alterar nenhuma resposta. Previsao ausente conta para o denominador da cobertura. O fechamento usa o evento `PassagemParada` que ja nasce no pipeline, com erro contra o cruzamento interpolado e marca de dentro ou fora do intervalo entre cruzamento e GPS; previsao expirada sem cruzamento vira sem desfecho, nao erro zero.
- Agregados em `EtaShadowAgregados`, uma linha por metodo, linha, horizonte previsto, tipo de dia e faixa no horario do Rio: capturadas, sem previsao, fechadas, sem desfecho, soma de erro, erro absoluto, quadrados, acertos em 1/2/5 min, saltos do numero exibido acima de 3 e 5 min, atualizacoes sem sentido, perdas de identidade e segundos invisivel. Gravacao aditiva em lote a cada minuto; tamanho fisico conferido a cada flush contra o orcamento de 250 MB, com a coleta parando sozinha no teto. Leitura em `GET /admin/eta-shadow`, protegida pela chave de admin, e resumo em log a cada hora.
- Contadores de identidade observam as posicoes enriquecidas de cada ciclo GPS, com teto de veiculos acompanhados. Nenhum comportamento do Radar muda nesta etapa; heranca de sentido entre APIs e etapa seguinte.
- Migration `20261220010000_EtaShadowAgregados` manual em producao, como as demais, antes do deploy. Para ligar depois do deploy: `EtaShadow__Enabled=true` no `.env` do servidor. Sem variavel de API descontinuada e sem coleta bruta.
- Build Release aprovado com seis avisos preexistentes. Testes novos do shadow aprovados por harness de invocacao direta (7/7); a suite via testhost nao conecta neste ambiente, validar no CI offline, que passou a incluir a classe nova.

## 2026-12-20 - Leitura admin do shadow do ETA

- `GET /admin/eta-shadow` vira visao geral para acompanhar pelo Swagger (documento admin, chave no Authorize): estado da coleta com motivo quando inativa, contadores desde a subida do processo e ultimas atividades, pendentes e celulas aguardando flush em memoria, ultimo flush com celulas gravadas e erro mais recente, tamanho fisico da tabela contra o orcamento de 250 MB, amostragem vigente e totais com quebra por linha e por horizonte. Filtro opcional `linha` nos totais e resumos.
- `GET /admin/eta-shadow/celulas` lista as celulas gravadas com filtros `linha`, `horizonte`, `tipoDia` e `faixa`; `GET /admin/eta-shadow/linhas/{codigoLinha}` resume uma linha com totais, quebra por horizonte e celulas, respondendo mesmo sem dado ainda. Metricas derivadas na leitura: cobertura, taxa de fechamento e de sem desfecho, erro medio com sinal, erro absoluto medio, RMSE, acertos em 1/2/5 min em percentual, saltos em percentual e segundos invisivel medio por perda de identidade; percentual sem denominador vem nulo.
- `GET /admin/eta-shadow/grafico` devolve a foto atual dos agregados em series rotulos/valores por horizonte e por linha, formato pronto para grafico. Serie temporal de verdade (erro, p90 por histograma e acertos ao longo de horas e dias, com retencao e teto) fica como fatia seguinte no desenho, porque pede tabela nova com dimensao de tempo.
- O worker registra cada flush e erro de flush no servico, sem mudar a coleta. Sem migration nova e sem mudanca no app.

## 2026-12-20 - Correcao da leitura admin do shadow do ETA

- Os endpoints `GET /admin/eta-shadow*` retornavam 500 em producao: os filtros opcionais de `EtaShadowRepository.ListarAsync` iam como parametro nulo sem tipo declarado, e o Postgres recusa inferir o tipo no padrao `(@filtro IS NULL OR coluna = @filtro)` com erro 42P08. Os quatro filtros passam a ir como parametro `varchar` tipado, nulo ou nao. A gravacao do flush nao tinha o problema, todos os valores sao nao nulos e tipados pelo valor.
- Sem migration nova e sem mudanca no app. Build Release aprovado com seis avisos preexistentes.

## 2026-12-20 - Amostragem do shadow sem duplicar, resumao e secoes do admin

- A lista de linhas sempre amostradas vinha duplicada na leitura admin: o binder de configuracao soma o array do `appsettings.json` ao padrao da classe de opcoes. A atribuicao de `LinhasAmostradas` agora deduplica preservando a ordem, ignorando caixa e espacos.
- Novo `GET /admin/eta-shadow/resumo`, com filtro opcional `linha`: foto curta em uma tela com coleta viva, pendentes, ultimo flush, tamanho contra o orcamento, capturadas, cobertura, erro medio e absoluto em minutos, acertos de 2 e 5 min, saltos acima de 5 min, perdas de identidade, quebra por horizonte e linhas com mais amostra. Sem migration nova.
- O documento admin do Swagger separa as secoes por area: `Admin · ETA Shadow`, `Admin · Avisos` e `Admin · Reportes`; o restante segue em `Administracao`. Rotas e contratos nao mudam, so as tags.
- Build Release aprovado com seis avisos preexistentes. Testes do shadow e das tags aprovados por invocacao direta (15/16; o teste OpenAPI completo esbarra em versao de assembly do harness, validar no CI offline).

## 2026-12-20 - Coleta automatica do shadow do ETA

- A captura do shadow dependia de usuario consultar parada ou do Radar processar, amostra lenta e enviesada enquanto nao ha uso real em escala. Novo worker de coleta automatica consulta paradas em rotacao a cada minuto pelo mesmo servico da folha de chegadas, entao a previsao capturada e o numero exibido ao usuario, com a mesma suavizacao, e o fechamento segue pelo cruzamento ja existente.
- Linhas sempre amostradas (621, 862, 371, 622, 852, 866, 863, SP805, 652, 872, 838, 855, 884) entram em rotacao, uma parada por linha e ciclo, com a parada avancando a cada visita para cobrir o itinerario; o restante do orcamento vai para paradas das demais linhas rodoviarias em rotacao, com a captura filtrando os veiculos pela amostra deterministica de 10%. Veiculos a caminho da parada consultada estao espalhados pelo trajeto, entao cada consulta rende horizontes variados.
- Orcamento pensado para o servidor caseiro: no maximo 8 paradas por ciclo de 60 s, consultas sequenciais com teto de 20 s por ciclo, catalogo de paradas em cache por uma hora, ciclo pulado com pendentes acima de tres quartos do teto e disjuntor que pausa a coleta por 10 min apos tres falhas seguidas. Desligavel por `EtaShadow__ColetaAutomatica=false`; limites novos validados na subida como os demais, configuracao invalida desliga a coleta sem derrubar a API.
- Leitura admin ganha o bloco `coletaAutomatica` na visao geral e os campos de ultimo ciclo no resumo, para acompanhar pelo Swagger se o worker esta consultando sozinho. Sem migration nova e sem mudanca no app; com o shadow ja ligado no servidor, a coleta comeca no deploy.
- Build Release aprovado com seis avisos preexistentes. Testes do shadow aprovados por invocacao direta (15/15, incluindo seletor, rotacao e opcoes da coleta); a suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-20 - Serie temporal do shadow do ETA

- Novo `GET /admin/eta-shadow/serie` com pontos por hora no horario do Rio (balde gravado em UTC), filtros `linha`, `horizonte` e `dias` de 1 a 90: capturadas, cobertura, fechadas, sem desfecho, erro medio e absoluto em minutos, acerto de 5 min, saltos, perdas de identidade e p90 do erro absoluto aproximado por histograma de 12 bins. Balde recente vem marcado `parcial`, porque ainda recebe fechamentos e expiracoes.
- Tabela nova `EtaShadowSerieHora`, uma linha por hora, linha e horizonte, escrita aditiva no mesmo flush dos agregados. Serie so das linhas sempre amostradas; o restante soma na sentinela de rede `*`, para limitar o numero de baldes no servidor. Retencao de 90 dias por padrao (`EtaShadow__SerieRetencaoDias`), podada no flush, e o tamanho fisico conferido contra o teto de 250 MB passa a somar agregados e serie.
- Migration `20261220130000_EtaShadowSerieHora` manual em producao antes do deploy, como as demais, com registro em `__EFMigrationsHistory`; sem ela a API nao sobe em producao e o flush da serie falharia.

## 2026-12-20 - Login do painel admin

- `POST /admin/login` confere a senha contra hash PBKDF2 do ambiente (`SEGURANCA__SENHA_ADMIN_HASH`, formato sem `$` para o merge do `.env` no deploy aceitar) e devolve sessao em cookie httpOnly assinado com segredo proprio (`SEGURANCA__SESSAO_ADMIN_SEGREDO`, minimo 32 caracteres; duracao `SEGURANCA__SESSAO_ADMIN_HORAS`, padrao 12). `POST /admin/logout` apaga o cookie e `GET /admin/sessao` diz se a sessao vale. Trocar a senha invalida as sessoes abertas; logout apaga o cookie, token copiado vale ate expirar.
- O middleware administrativo aceita cookie de sessao ou `X-Admin-Key`: painel entra com cookie, Swagger e scripts seguem com a chave, que nunca vai para o navegador. Login isento da chave so no middleware, mantendo o rate limit administrativo apertado. Sem chave e sem login configurado, continua 503 fechado.
- CORS passa a rodar antes da chave para o preflight do navegador nao tomar 401. Origem do painel precisa estar em `CORS__ORIGINS__*` no servidor quando o painel morar em outra origem.
- Gerador de hash no proprio binario: `dotnet NoPonto.dll --hash-senha-admin` le a senha do terminal e imprime a linha pronta do `.env`, sem a senha passar por chat.

## 2026-12-20 - Testes da serie do ETA e das tags do admin

- O teste do p90 esperava o erro exato de 120 s, mas o histograma so guarda o bin de 60 a 120 s; o p90 interpolado dentro do bin e 114 s, que e a leitura aproximada que a serie promete. Teste corrigido, calculo sem mudanca.
- A secao `Admin · Login` do Swagger, das rotas de login do painel, entrou na lista de tags esperadas do teste OpenAPI, com cobertura da rota `POST /admin/login` e do mapeamento do controller.

## 2026-12-20 - Saude do servidor no painel admin

- Novo `GET /admin/servidor`, leitura estreita para a tela de servidor do painel: tempo ativo, memoria e threads do processo da API, processadores, discos visiveis de dentro do container e tamanho total do banco. Sem socket do Docker, sem comando externo e sem migration; falha ao ler o tamanho do banco vira campo nulo, nao erro da foto inteira.
- Secao `Admin · Servidor` no documento admin do Swagger, com cobertura no teste de tags.

## 2026-12-20 - Limite de tentativas do login do painel

- `POST /admin/login` ganha limite proprio por IP, alem do rate limiting administrativo geral: 5 senhas erradas em 15 minutos bloqueiam novas tentativas por 15 minutos, dobrando a cada bloqueio seguido (30, depois 60 no teto) e zerando a escala apos um dia sem bloqueio ou com um login certo, que tambem limpa o contador de falhas.
- Bloqueado responde 429 com `Retry-After`, codigo `login_bloqueado` e mensagem com o tempo de espera, igual para senha certa ou errada; a conferencia PBKDF2 nem roda durante o bloqueio. A quinta falha ja responde 429.
- Estado em memoria no processo, limitado a 4096 IPs com despejo de quem esta parado; sem migration e sem Redis. Reiniciar a API zera os bloqueios. O IP e o `RemoteIpAddress`, ja reescrito pelo `X-Forwarded-For` quando `SEGURANCA__CONFIAR_PROXY` esta ligado; o header cru nunca e lido no login.
- Ajustes opcionais no ambiente: `SEGURANCA__LOGIN_ADMIN_MAX_FALHAS`, `SEGURANCA__LOGIN_ADMIN_JANELA_MINUTOS` e `SEGURANCA__LOGIN_ADMIN_BLOQUEIO_MINUTOS`, com os padroes acima.

## 2026-12-20 - Leituras de operacao do painel admin

- Novo `AdminPainelController` (fora de `Controllers/Admin`, secao `Admin · Painel` no Swagger) com cinco leituras para o painel: historico de fontes, instalacoes, versoes, estatisticas de reportes e linhas do shadow. Protegidas pela chave de admin ou sessao do painel, como as demais rotas em `/admin`. Sem migration e sem socket do Docker.
- `GET /admin/fontes/historico?horas=24` (1 a 48): worker amostra `TransportSourceHealth.Capture()` a cada 60s, com amostra inicial imediata, em anel em memoria de 48h. Resposta traz amostras por fonte (sppo, brt, trem, its, gtfsRt) e transicoes de status derivadas das amostras. Reiniciar a API zera o historico.
- `GET /admin/painel/instalacoes`: contagens agregadas dos tokens de push (total, confirmados, proprios, radar, atualizados em 24h/7d, por plataforma e versao), sem expor token, fingerprint ou id. `AvisosPushToken` ganha plataforma, versao e atualizadoEm opcionais, lidos do enrollment proprio no Redis; token do Radar fica como "não informado".
- `GET /admin/painel/versoes`: versao recente, minima suportada e URL de atualizacao configuradas, com distribuicao de versoes entre aparelhos com push e reportes.
- `GET /admin/reportes/estatisticas?dias=30` (7 a 90): totais por estado e tipo (problema, sugestao, outro, normalizando variantes), respondidos e tempo medio de resposta, quebras por plataforma e versao e serie por dia no horario do Rio preenchendo dias vazios. Janela dos ultimos dias corridos incluindo hoje.
- `GET /admin/eta-shadow/linhas-disponiveis?q=838`: linhas com agregado gravado agrupadas, busca por trecho do codigo, ordenadas por capturadas, teto de 50, com cobertura, erro absoluto medio e marca de serie disponivel para as linhas sempre amostradas.

## 2026-12-21 - Fallback em standby nao e queda no health

- `TransportSourceHealth` passa a conhecer o papel dos provedores de onibus pela configuracao `GpsSources`: no fallback completo, o provedor que espera a primária falhar nao coleta, entao sucesso antigo com zero falhas vira `standby`/`fallback_standby` em vez de `unavailable`/`polling_stalled`.
- Fallback nunca acionado continua `unknown`/`no_telemetry`; fallback acionado e falhando continua degradado e indisponivel apos falhas repetidas.
- Na hibrida simultanea os dois provedores continuam continuos e sujeitos a `polling_stalled`. Arquitetura dupla preservada nos dois sentidos do par ITS/GTFS-RT, sem mudanca de fiação, migration ou variavel nova.

## 2026-12-21 - Fachada admin de tarifas e pagamentos

- Novo `AdminTarifasController` em `/admin/tarifas`, para a tela de tarifas do painel, que so alcanca rotas em `/admin` pelo proxy. Protegido pela chave de admin ou sessao do painel, como as demais rotas administrativas; secao `Admin · Tarifas` no documento admin do Swagger.
- `GET /admin/tarifas` devolve a foto agregada numa leitura so: modais com tarifa padrao (valor, fonte e atualizado em, ou nulo sem valor definido) e formas vinculadas, catalogo completo de formas de pagamento e somente as linhas com excecao de tarifa ou vinculo proprio, com codigo, nome e modal. Linha sem excecao nao aparece, porque herda o modal.
- Escrita espelhando os endpoints existentes sob `/admin/tarifas/...`, chamando o mesmo `TarifaService` e as mesmas validacoes, sem duplicar regra: definir e remover tarifa de modal e de linha, criar e atualizar forma de pagamento (icone do catalogo e cor `#RRGGBB`), vincular e desvincular forma em modal e em linha. Sem migration e sem mudanca nos contratos publicos.
- `GET /admin/tarifas/linhas?busca=838` busca linhas por trecho do codigo ou do nome, no maximo 20, com id, codigo, nome e modal, para a tela criar excecao de linha nova; busca vazia retorna lista vazia. `DELETE /admin/tarifas/formas-pagamento/{id}` exclui a forma do catalogo desvinculando de todos os modais e linhas na mesma transacao (a FK do vinculo e Restrict) e responde quantos vinculos foram removidos; forma inexistente retorna 404.
- Testes novos da montagem do agregado, da classificacao das rotas como administrativas e da delegacao da escrita ao servico, na allowlist offline. Build Release aprovado com seis avisos preexistentes; a suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-21 - Area admin de estrutura, paginacao e icones ampliados

- Novo `AdminEstruturaController` em `/admin/estrutura` (secao `Admin · Estrutura` no Swagger admin), para a tela de estrutura do painel, que so alcanca rotas em `/admin` pelo proxy. Leitura: modais, linhas paginadas com filtros (busca sem acento, modal, tipo de rota, com excecao de tarifa) e contagens de sentidos/padroes/paradas da versao atual, detalhe da linha com sentidos/padroes e tarifa resumida, detalhe do padrao com historico de versoes, versao com geometria GeoJSON e ocorrencias (`modo=mapa` simplifica para exibicao, `modo=edicao` integral, coordenadas com 7 casas), paradas paginadas, paradas proximas por raio com PostGIS, detalhe da parada com impacto nas versoes atuais e auditoria paginada.
- Paginacao e ordenacao declarativa compartilhadas (`ConsultaAdmin`): `page`/`pageSize` validados (pageSize de 1 a 100) e `ordenar` com "-" para decrescente e allowlist por endpoint; campo fora da lista retorna 400, nunca SQL com campo livre. Resposta paginada no formato existente (`pagina`, `tamanhoPagina`, `totalRegistros`, `totalPaginas`, `itens`).
- Escrita segura de itinerario: versao de padrao continua imutavel. `POST /admin/estrutura/padroes/{id}/versoes` cria versao nova (geometria e/ou ocorrencias; o que nao vier copia da base), recalculando projecao, distancias e comprimento no PostGIS, com hash canonico e reuso de versao identica existente, validacoes de geometria/ocorrencias/monotonicidade/distancia lateral (aviso acima de 50 m, bloqueio acima de 300 m) e CAS em `versaoBaseId` (409 se a atual mudou). `publicar=true` troca `VersaoAtualId` na mesma transacao; `publicar=false` grava rascunho `PENDENTE`. `POST .../versoes/{versaoId}/publicar` publica rascunho ou faz rollback com CAS em `versaoEsperadaId`. Veiculo em viagem segue na versao antiga pela histerese existente.
- Diff de ocorrencias da publicacao gravado como `OverrideOcorrenciaPadrao` (incluir/excluir/mover), obsoletando os anteriores. Ninguem consome override hoje, entao reimportacao pode sobrescrever versao manual publicada; o registro fica para reaplicacao futura.
- Mover pino de parada (`PUT /admin/estrutura/paradas/{id}/localizacao`) e no lugar, porque nao afeta fracao nem matching; bloqueio acima de 2 km sem confirmacao explicita e justificativa obrigatoria. Sobrevive a reimportacao de onibus/BRT; a de trem sobrescreve a posicao.
- Auditoria append-only nova em `AuditoriaAdminEstrutura`, gravada na mesma transacao de cada escrita, com ator `sessao` ou `chave` (o middleware passa a expor a via no `HttpContext`), antes/depois em jsonb e justificativa. Migration `20261221052839_AuditoriaAdminEstrutura` manual em producao antes do deploy, como as demais.
- Tarifas: `GET /admin/tarifas/excecoes` lista excecoes por linha paginadas com busca/modal/fonte e ordenacao por allowlist, sem mudar a foto agregada de `GET /admin/tarifas`. Catalogo de icones das formas ampliado de 6 para 16 nomes Lucide (todos com ate 20 caracteres) e exposto em `GET /admin/tarifas/icones`. Aceitar icone novo no backend nao quebra o app antigo; usar o icone numa forma antes do app ter fallback para nome desconhecido e que quebra a exibicao nele, entao a troca no catalogo espera o frontend.
- Gzip passa a valer tambem para `GET /admin/estrutura/*`, alem das rotas publicas grandes; escrita e sessao continuam sem compressao. Nenhum contrato publico muda: tudo novo sob `/admin`, aditivo.
- Testes novos de parser de ordenacao, paginacao, validacoes de edicao, diff, hash, rotas administrativas, gzip e icones na allowlist offline, mais integracao PostgreSQL/PostGIS de CAS, publicacao, rollback, mover pino e auditoria para banco descartavel explicito. Build Release aprovado com seis avisos preexistentes; a suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-21 - Reconciliacao de contrato adm x backend (tarifas)

- `GET /admin/tarifas` enxugado: nao traz mais `linhas` (todas as excecoes e vinculos a cada leitura); devolve modais, catalogo de formas e `totalExcecoes`. Quem consome e so o painel admin, atualizado junto.
- `GET /admin/tarifas/excecoes` passa a listar linhas com excecao de tarifa OU vinculo proprio de formas, com `formasPagamento` vinculadas de cada linha da pagina. Linha so com formas vem com `valor`/`fonte`/`tarifaId`/timestamps nulos (herda o modal), para o vinculo continuar gerenciavel sem o agregado. Filtro `fonte` continua so `MANUAL` ou `ARCGIS_SPPO` e casa apenas quem tem excecao daquela fonte.
- Sem migration e sem mudanca em contrato publico; mudanca restrita a fachada admin de tarifas.

## 2026-12-21 - Migration automatica no deploy

- Migration deixa de ser manual em producao. No deploy da main, depois do pull da imagem candidata e antes de gravar estado ou trocar a API, o executor roda `--deploy-migrations verificar` na propria imagem candidata, com o ambiente que ela vai usar e na rede do container atual. Sem pendente, e no-op e nenhum backup e feito.
- Havendo pendente, o executor grava backup do banco com `pg_dump -Fc` a partir do container do Postgres, em `backups/` do diretorio de estado do deploy, nomeado com data e commit, permissao 600 e rotacao dos 3 mais recentes. Falha no backup aborta o deploy antes de qualquer mudanca.
- `--deploy-migrations aplicar` confere a trava de operacao destrutiva no SQL gerado de cada migration pendente, pega advisory lock de sessao no Postgres, reconfere as pendentes dentro do lock e aplica com o EF, registrando em `__EFMigrationsHistory`. Reaplicar e no-op. Falha aborta o deploy com a API antiga e o metadata intactos; o rollback de imagem existente continua igual e nao reverte migration aditiva, que por desenho nao quebra a API anterior.
- Trava destrutiva: DROP TABLE/COLUMN/CONSTRAINT/TYPE/SEQUENCE/VIEW/FUNCTION/SCHEMA, RENAME, ALTER COLUMN TYPE ou SET NOT NULL, TRUNCATE e DELETE FROM bloqueiam o deploy antes da troca, nomeando a migration. Liberacao e explicita e auditavel: linha com o id e o motivo em `NoPonto/migrations-liberadas.txt`, no mesmo PR da migration; o arquivo viaja dentro da imagem. Migration destrutiva continua pedindo desenho em etapas, primeiro a versao que adiciona e para de usar, depois a que remove.
- A migration `20261221052839_AuditoriaAdminEstrutura` deste PR e aditiva (tabela e indices novos) e sobe automatica neste deploy, sem SQL manual. Startup em producao continua bloqueando com migration pendente, agora como rede de seguranca do deploy, nao como ritual manual.
- Testes: detector de operacao destrutiva e leitura de liberacoes em `DeployMigrationsCommandTests` na allowlist offline; testes do executor com fakes cobrindo no-op sem backup, backup antes de aplicar com rotacao, falha de backup e de aplicacao abortando sem trocar a API, destrutiva sem liberacao abortando e ordem migrations antes da troca. Suite Python do deploy aprovada; build Release aprovado com os seis avisos preexistentes.

## 2026-12-21 - Correcao de ordenacao calculada no admin (CI)

- O CI offline reprovou `AdminEstruturaTests.ConsultaDeLinhasTraduzParaSql`: ordenar linhas por `qtdParadas` sobre a propriedade calculada do DTO projetado (contagem em subconsulta) nao traduz para SQL no EF e quebraria em producao nessa ordenacao.
- Correcao: ordenacao aplicada sobre a entidade, antes da projecao e da paginacao, repetindo a contagem/subconsulta na chave. Vale para linhas (`qtdParadas`) e para excecoes de tarifa (`valor`, `atualizadoEmUtc`), mesmo padrao. Paradas (`nome`, `codigo`) e auditoria (`criadoEmUtc`, `acao`) ordenam por coluna direta e nao tinham o problema. Contrato e ordenacoes do endpoint nao mudam.
- Teste de traducao de linhas passa a exercitar os metodos reais do servico e ganhou equivalente para excecoes (`-atualizadoEmUtc`, `-valor`). Build Release aprovado com os seis avisos preexistentes; suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-21 - Correcao da lista de paradas do admin (500 em producao)

- Depois do deploy do #154, a tela Cadastros > Paradas respondia 500 de forma persistente, enquanto Linhas e Tarifas carregavam. Causa reproduzida fora do servidor: `ListarParadasAsync` ordenava sobre o DTO ja projetado. Mesmo ordenando por coluna direta (`nome`, `codigo`), a projecao carrega a contagem distinta de padroes em subconsulta e o EF nao traduz a ordenacao sobre essa projecao para SQL (`InvalidOperationException`). A nota anterior de que paradas nao tinha o problema estava errada: o problema nao e a chave ser calculada, e ordenar sobre projecao com subconsulta.
- Correcao no mesmo padrao de linhas/excecoes: ordenacao sobre a entidade (`OrdenarParadas`) antes da projecao (`ProjetarParadas`) e da paginacao; total contado sobre a consulta filtrada, sem projecao. Contrato, filtros e ordenacoes do endpoint nao mudam. Sem migration.
- Conferidos os demais endpoints novos de paradas: proximas usa SQL cru PostGIS, detalhe/impacto projeta sem ordenar sobre o DTO (impacto ordena em memoria) e mover pino nao ordena projecao; nenhum compartilha o padrao. Auditoria ja ordenava sobre a entidade.
- Teste de traducao SQL novo para paradas (`nome` e `-codigo,nome`) exercitando os metodos reais do servico, na allowlist offline pela classe `AdminEstruturaTests`. Build Release aprovado; suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-21 - Deploy recusava estado editado a mao sem dizer onde

- O deploy do merge do #155 falhou em 11s com `Release failed: AssertionError` seco. Causa: a ativacao manual da flag de mudanca operacional editou `ci-active.json` no servidor recriando o arquivo com permissao padrao (644), e `radar_private` exige arquivo de estado privado (600) antes de qualquer troca. A API antiga continuou no ar; destravar e `chmod 600` no arquivo e reexecutar o job, sem perder a flag.
- Correcao de diagnostico: `radar_private` passa a nomear caminho e permissao atual na assercao, e o tratador principal imprime a mensagem de `AssertionError` (so mensagens proprias: caminho, nome de chave e modo, nunca conteudo nem saida de subprocesso).
- Teste novo em `test_ci_release.py` cobrindo permissao aberta nomeando caminho/modo e 600 passando.

## 2026-12-21 - Ativacao em teste de versao de padrao

- Nova ativacao temporaria de versao na area admin de estrutura: `POST /admin/estrutura/padroes/{id}/versoes/{versaoId}/ativar-teste` com CAS em `versaoEsperadaId` (409 `versao_desatualizada`), `duracaoMinutos` de 1 a 60 (padrao 10) e justificativa obrigatoria. A versao em teste vira `VersaoAtualId` na hora; versao `REJEITADA` nao ativa, a ja atual nao entra em teste e so ha um teste vigente por padrao (409 `teste_em_andamento`, inclusive para publicar por cima do teste; rascunho continua permitido).
- `POST .../teste/confirmar` torna a versao definitiva, gravando os overrides do diff como a publicacao direta; `POST .../teste/recusar` volta para a anterior guardada. Sem teste vigente, os dois respondem 409 `sem_teste_em_andamento`. As tres escritas devolvem o detalhe do padrao, que passa a trazer o campo `teste` (nulo fora de teste; versao, anterior, inicio e expiracao durante), tambem presente no padrao dentro do detalhe da linha.
- Estado do teste gravado no proprio `PadraoOperacional` (versao em teste, anterior guardada, inicio e prazo), sobrevivendo a restart. Expiracao automatica em duas vias: worker a cada 30 s consultando so testes vencidos pelo indice parcial em `TesteExpiraEmUtc` (primeira passada na subida) e checagem preguicosa nas leituras de detalhe e nas escritas do padrao. Se a atual mudou por outro caminho durante o teste, expirar/recusar nao sobrescreve: so limpa o teste; confirmar nesse estado responde 409.
- Auditoria append-only registra `VERSAO_TESTE_ATIVADA`, `VERSAO_TESTE_CONFIRMADA`, `VERSAO_TESTE_RECUSADA` e `VERSAO_TESTE_EXPIRADA` com antes/depois e justificativa quando houver; expiracao usa ator novo `sistema`. Migration `20261221170408_AtivacaoTestePadrao` aditiva (colunas anulaveis, indice parcial, FKs compostas das versoes do teste e check de consistencia), com o unico DROP sendo o check de ator da auditoria recriado mais largo para aceitar `sistema`, liberado em `migrations-liberadas.txt`; sobe automatica no deploy e a API anterior ignora as colunas novas.
- Contrato publico intacto: o app so le `VersaoAtualId` e veiculo em viagem segue na versao antiga pela histerese existente. Testes novos offline de duracao, montagem do campo `teste`, regra de reversao, rotas, traducao SQL da varredura e snapshot sem mudanca pendente, mais integracao PostgreSQL de ativar/confirmar/recusar/expirar, CAS, teste duplicado, rejeitada e atual divergida para banco descartavel explicito. Build Release aprovado com os seis avisos preexistentes e testes novos aprovados por invocacao direta (15/15 com vizinhos da classe); o testhost nao conectou neste ambiente e nao ha PostgreSQL local, entao a suite completa fica para o CI offline e a integracao para banco descartavel.

## 2026-12-21 - Publicar rascunho e ativar em teste davam 500

- Em producao, ativar em teste a versao nova do sentido Campo Grande da 884 respondeu 500, e publicar definitivo o mesmo conteudo tambem. Criar o rascunho funcionou; os dois caminhos que falham sao os que promovem um rascunho `PENDENTE` a versao atual.
- Causa: o trigger `TR_PadroesVersoes_Imutavel` bloqueia UPDATE em versao que ja e a atual do padrao, aceitando so carimbar `PublicadoEmUtc`. `PublicarInternoAsync` trocava `VersaoAtualId` primeiro e so depois mudava `ResultadoValidacao` de `PENDENTE` para `VALIDA` no SaveChanges, estourando a trigger e derrubando a transacao. Em `AtivarTesteVersaoAsync` os dois UPDATEs iam no mesmo lote do SaveChanges, sem ordem garantida. Publicar conteudo novo direto funcionava porque a versao ja nasce `VALIDA` no INSERT; o defeito aparecia ao promover rascunho existente, inclusive reutilizando o rascunho pelo hash com `publicar=true`.
- Correcao nos dois caminhos, mesma transacao: marcar a versao `VALIDA` e carimbar `PublicadoEmUtc` gravando antes de ela virar a atual. Confirmar/recusar/expirar nao atualizam a versao, so o padrao, e nao compartilham o defeito. Sem migration e sem mudanca de contrato.
- Teste de integracao PostgreSQL novo reproduzindo a sequencia do painel: criar rascunho e mandar o mesmo conteudo com `publicar=true` reutilizando e publicando. Os testes de integracao existentes de publicar rascunho e ativar em teste cobrem os outros dois caminhos; eles exigem banco descartavel explicito e nao rodam no CI offline, por isso o defeito passou. Build Release aprovado.

## 2026-12-21 - Versao anunciada persistida e anuncio idempotente

- Novo `POST /admin/app-versao` (chave de admin ou sessao do painel, como o resto de `/admin`) para o CI de APK anunciar a release sem mexer em variavel de ambiente nem reiniciar a API: corpo `{versao, url, urlApk?, tamanhoBytes?, sha256?, anunciar?}`, compativel com o payload que o workflow ja manda (`versao`, `url`, `anunciar`). `urlApk` e o link direto do APK para o download dentro do app; se a propria `url` ja terminar em `.apk`, ela vira tambem a url de download.
- Tabela nova `AppVersoesAnunciadas`, uma linha por versao (indice unico): url, url do APK, tamanho, SHA-256 (hex minusculo, validado e com check no banco), criado/atualizado e carimbo do push. Migration `20261221184846_AppVersaoAnunciada` aditiva (tabela e indices novos), sobe automatica no deploy; a API anterior ignora a tabela.
- Idempotencia: versao nova com `anunciar=true` dispara o push uma vez e carimba `PushEnviadoEmUtc`; repetir a chamada com a mesma versao atualiza url/tamanho/hash sem disparar outro push (`jaAnunciada=true`, `pushStatus=ja_anunciada`), entao reexecutar o workflow nao vira spam. Registro sem anunciar ou push que nao saiu (`bloqueado`/`falhou`) nao carimba: a proxima chamada com `anunciar=true` dispara. Corrida entre duas chamadas da mesma versao cai no indice unico e a segunda so devolve o estado.
- `GET /app/versao` passa a preferir o registro mais recente do banco e cai para `AppVersao__*` sem registro; `versaoMinimaSuportada` continua do ambiente. Campos originais intactos e tres novos ao final (`urlApk`, `tamanhoBytes`, `sha256`, nulos vindos so do ambiente), para o app baixar o APK por dentro, conferir tamanho/hash e abrir o instalador. O push de atualizacao passa a levar os mesmos campos nos dados.
- `POST /admin/avisos/anunciar-atualizacao` (botao do painel) continua manual e passa a anunciar a versao vigente do banco quando houver; reanunciar pelo painel segue sendo decisao de quem clicou, fora da idempotencia do CI.
- Testes novos `AppVersaoAnunciadaTests` na allowlist offline: push uma vez por versao, status que carimba ou nao, payload atual do workflow valido sem campos novos, validacao, normalizacao de hash e deducao da url do APK, leitura publica banco/ambiente, rota administrativa e traducao SQL da consulta da versao vigente, indice unico e snapshot sem mudanca pendente. Build Release aprovado com os seis avisos preexistentes; o testhost nao conecta neste ambiente, entao a suite fica para o CI offline e o fluxo completo com banco para integracao com PostgreSQL descartavel.

## 2026-12-21 - Vinculo de formas de pagamento em lote nas linhas

- Novo `POST /admin/tarifas/linhas/formas-pagamento/lote` para a selecao multipla das excecoes do painel (ex.: 884 e SN884 com Jae e Pix de uma vez, sem um PUT por par). Corpo `{ linhaIds, formaPagamentoIds, vincular }`; resposta `{ linhas, alterados, jaEstavam }`, com linhas distintas pedidas, vinculos criados ou removidos e pares que ja estavam no estado pedido. Mesma protecao das demais rotas `/admin/tarifas` (chave de admin ou sessao do painel) e secao `Admin · Tarifas` no Swagger.
- Transacional e idempotente: existencia de todas as linhas e formas conferida em duas consultas em lote dentro da transacao, antes de escrever; id inexistente retorna 404 sem escrita parcial. Limites de 1 a 1000 linhas distintas e 1 a 32 formas distintas (400 fora disso), duplicados no corpo deduplicados.
- Escrita numa instrucao so, sem N+1: vincular e o produto cartesiano linhas x formas com `unnest` e `ON CONFLICT DO NOTHING` no `TarifasStore` (par existente nao conta como alterado, mesmo com escrita concorrente), desvincular e um delete por conjuntos. Sem migration e sem mudanca nos contratos publicos nem nos endpoints um a um.
- Testes novos: limites, deduplicacao e rota administrativa na allowlist offline (`AdminTarifasTests`, mais a tag no `SwaggerGroupsTests`) e integracao PostgreSQL de vincular/desvincular em lote, repeticao idempotente e id inexistente sem escrita parcial para banco descartavel explicito. Build Release aprovado; a suite via testhost nao conecta neste ambiente, validar no CI offline.

## 2026-12-21 - Deploy mudo por 15 min e lock orfao no servidor

- O deploy do merge do #159 ficou 15 min sem nenhuma linha de log na etapa SSH e morreu pelo timeout do job, com a API antiga no ar. A reexecucao seguinte falhou em 3 s com `Release failed: BlockingIOError`. Causa encadeada: o processo remoto do primeiro deploy continuou vivo no servidor segurando `deploy.lock` (flock nao bloqueante), e o segundo deploy bateu nesse lock. O log mudo vinha de saida bufferizada do Python via SSH somada a passos longos sem progresso (verificacao de migrations com timeout de 900 s, igual ao teto do job).
- Correcao de diagnostico e de teto: `python3 -u` no SSH e log com flush nomeando cada passo longo (pull, verificar/aplicar migrations, backup, troca e health check); timeouts internos abaixo do teto do job (verificar 300 s, aplicar e backup 600 s) para falha virar erro nomeado em vez de timeout mudo com processo orfao; lock centralizado em `deploy_lock`, gravando o pid no arquivo e recusando com caminho e pid do dono em vez de `BlockingIOError` seco.
- Destravar no servidor e conferir o processo dono do lock antes de reexecutar; nao matar as cegas, porque o processo pode estar no meio de migration/backup. Teste novo em `test_ci_release.py` cobrindo lock ocupado nomeando caminho/pid e lock livre gravando pid.

## 2026-12-21 - Teste do launcher SSH acompanhando o python3 -u

- O CI do merge do #161 falhou em um teste de 89 na etapa de scripts do deploy: o fake de SSH em `test_ssh_launcher_preserves_host_verification_and_cleans_key` ainda esperava `python3 -I - ci` no comando remoto, mas o launcher passou a usar `python3 -u -I - ci` para o log do deploy nao ficar bufferizado. O `-I` (modo isolado) continua; so entrou o `-u`.
- Correcao so no teste, esperando a invocacao atual completa. Suite de testes do deploy aprovada localmente.

## 2026-12-21 - Regua honesta do shadow do ETA atras de flag desligada

- O shadow guardava so somas: `PerdasIdentidade` conta a queda para sem sentido e `SegundosInvisivel` soma na recuperacao, sem histograma nem contagem de recuperadas, entao a duracao media misturava coortes e a cauda ficava invisivel. `SemDesfecho` era so contagem por linha/horizonte/faixa, sem causa: o pendente em memoria nao guardava sentido da previsao nem papel da parada, e nada registrava o estado do veiculo na expiracao. Do dado ja gravado nao da para derivar nem o histograma nem a causa das expiradas.
- Nova flag `EtaShadow:ReguaHonesta`, desligada por padrao no codigo e no `appsettings.json`. Desligada, captura, amostragem, fechamento, expiracao e contadores antigos nao mudam e nenhum mapa novo e alimentado. Ligada, acrescenta sobre a mesma amostragem: contadores de expiradas por causa observada na janela (identidade, troca de sentido, terminal, fim de servico ou perda de sinal, desconhecida) e histograma da duracao das perdas de identidade recuperadas em 10 bins (30 s a 1 h, ultimo aberto), nos agregados e na serie por hora. A soma do histograma e o numero de recuperadas; perda ainda aberta nao entra. Percentuais de causa sao sobre as expiradas classificadas, nao sobre o `SemDesfecho` historico.
- A classificacao usa so sinais existentes: sentido e papel da parada capturados com a flag ligada e a ultima observacao do veiculo no fluxo de identidade que o shadow ja recebe, com o mesmo teto de veiculos. Sem fonte nova e sem mudar o que e amostrado. Causa e observada na janela, nao prova; ativo no mesmo sentido sem cruzamento e desconhecida.
- Migration `20261221190000_EtaShadowReguaHonesta` aditiva: seis colunas novas com padrao zero em `EtaShadowAgregados` e `EtaShadowSerieHora`, sem tocar nos agregados gravados; sobe automatica no deploy e a API anterior ignora as colunas. Leitura admin expoe flag, causas, histograma e bordas em visao geral, resumo, celulas e serie, tudo aditivo.
- Ligar a flag so depois de fechar a leitura da coleta em andamento (27/12), com `EtaShadow__ReguaHonesta=true`, para nao misturar reguas no meio da medicao. Merge e deploy com a flag desligada nao contaminam a coleta, mas o restart do deploy perde os pendentes em memoria como em qualquer deploy.
- Testes novos em `EtaShadowTests` (ja na allowlist offline): flag desligada sem classificar nem histogramizar mantendo os contadores antigos, uma expirada por causa, histograma de recuperadas, bordas dos bins e percentuais sobre classificadas.

## 2026-12-21 - Memoria do veiculo em sombra atras de flag desligada

- Fatia seguinte do plano de identidade entre APIs, depois da captura offline provar que a ITS enxerga o veiculo durante a perda no GTFS-RT (93% do tempo ausente, mesmo ID, posicao fresca) e que o filtro `id_veiculo` e exato e cerca de 1070x menor que o feed completo. Novo `MemoriaVeiculoShadowService`: episodio de continuidade por veiculo em memoria, independente da fonte, com campos linha/sentido/padrao/progresso carregando proveniencia (valor, fonte, quando confirmado) e estados discretos confirmado/herdado/expirado por idade, sem score continuo.
- So observa e classifica, sem publicar nada: sumiu da fonte, voltou sem sentido, voltou em outro sentido, conflito entre fontes e recuperado, alem de observacoes fora de ordem ignoradas (GPS mais velho nunca regride o estado), overflow do teto e episodios expirados. Contadores do processo expostos de forma aditiva na visao geral de `/admin/eta-shadow` (`memoriaVeiculo`). Nao altera Radar, ETA, amostragem da coleta nem contrato publico; sem migration.
- Orcamento para o servidor caseiro: mesmo teto do mapa de identidade do shadow (`MaxVeiculos` 5000 por padrao, mesma faixa de validacao), expiracao do episodio por idade (30 min) e nenhuma consulta propria: a memoria le apenas as posicoes ja enriquecidas do ciclo, no mesmo ponto em que o shadow observa identidade, com falha engolida. Nunca dispara PostGIS, Redis ou rede.
- Flag `MemoriaVeiculo:Enabled` desligada por padrao no codigo e no `appsettings.json`; configuracao invalida desliga a observacao, nunca a API. Ligar so depois de fechar a leitura da coleta em andamento (27/12), com `MemoriaVeiculo__Enabled=true`, junto da regua honesta se for o caso. Rollback e voltar a flag para `false`: a memoria some sem deixar rastro, pois nada e persistido.
- Fonte complementar direcionada da ITS fica so como desenho medido nesta fatia: flag separada `MemoriaVeiculo:ItsComplementarEnabled`, desligada e sem nenhuma consulta feita. Ligar exige fatia propria com orcamento de rede/CPU medido no servidor, consultando so veiculos sumidos ou em terminal pelo filtro `id_veiculo`.
- Testes novos `MemoriaVeiculoShadowTests` na allowlist offline: desligada nao observa, classificacao de sumico e retornos, fora de ordem sem regredir, conflito entre fontes, teto com overflow, expiracao com campo herdado e opcoes invalidas.

## 2026-12-21 - Backup pre-migration leve apos timeout no deploy

- O deploy da run #332 (merge do #164) falhou antes de aplicar a migration `20261221190000_EtaShadowReguaHonesta`: o backup pre-migration gravou o dump por 10m22s em silencio e estourou o timeout interno de 600 s, morrendo com erro generico. API antiga seguiu no ar, nada trocou.
- Causa: o banco passa de 20 GB, quase tudo historico operacional regeneravel, e o dump era completo, single-thread e com compressao padrao (`pg_dump -Fc`) num servidor caseiro fraco. CPU de compressao e leitura do historico inteiro nao cabem no orcamento do job.
- Correcao no script de deploy: compressao leve (`-Z1`, troca tamanho por CPU), tabelas de historico regeneravel entram so com schema via `--exclude-table-data` (posicoes, passagens, eventos, telemetria, previsoes e agregados do shadow), timeout de 420 s com log de progresso a cada minuto (MB gravados e tempo), erro nomeando passo e timeout, e no estouro o grupo do processo e o `pg_dump` dentro do container sao encerrados para nao deixar orfao segurando disco nem lock.
- O backup continua protegendo estrutura e dado de negocio contra migration ruim; o que ele nao guarda mais e o historico regeneravel, que nao e necessario para desfazer migration aditiva. Rotacao de 3 backups e permissao 600 mantidas.
- Teste novo em `.deploy/test_deploy.py` cobrindo compressao leve, exclusao de dados do historico, causa nomeada e encerramento do processo no timeout.
- Destino do backup: os dumps ocupavam 9,9 GB no disco raiz (109 GB, 38 GB livres) e existe HD separado em `/mnt/backup` (293 GB, 215 GB livres). O script agora grava em `/mnt/backup/noponto-deploy-backups` quando o disco esta montado e gravavel, aceita `NOPONTO_DEPLOY_BACKUP_DIR` para outro destino e volta para a pasta de estado antiga quando o disco nao existe. Rotacao de 3 e permissao 600 mantidas; a pasta e criada pelo proprio deploy.
