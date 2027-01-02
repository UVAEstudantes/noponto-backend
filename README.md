# NoPonto Backend

[![CI, publicação e deploy](https://github.com/UVAEstudantes/noponto-backend/actions/workflows/deploy.yml/badge.svg)](https://github.com/UVAEstudantes/noponto-backend/actions/workflows/deploy.yml)
![.NET 9](https://img.shields.io/badge/.NET-9-512BD4)
![PostgreSQL e PostGIS](https://img.shields.io/badge/PostgreSQL-PostGIS-336791)
![Redis](https://img.shields.io/badge/Redis-DC382D)

API do **NoPonto**, plataforma de mobilidade urbana do Rio de Janeiro. O projeto nasceu como Trabalho de Conclusão de Curso (TCC), defendido com conceito 9, e continua evoluindo como produto: reúne o catálogo de linhas e paradas, as posições dos veículos, o cálculo de rotas, o Radar de espera e as rotinas, além de conta opcional, favoritos, avaliações, avisos, reportes e moderação.

Este repositório é o backend. O aplicativo, o site, o painel administrativo e as ferramentas de dados vivem em repositórios próprios, listados no fim deste arquivo.

## O que a API faz

- **Catálogo estrutural:** modais, linhas, sentidos, padrões, versões e paradas, com apelidos de linhas guardados no banco (códigos antigos resolvem para a linha atual). O catálogo tem 530 linhas.
- **Veículos em tempo real:** ônibus, BRT e VLT acompanhados pelas fontes de GPS, com normalização, deduplicação e matching geoespacial no PostGIS. As posições chegam ao aplicativo por HTTP e pelo hub SignalR.
- **Metrô, trem e barcas:** o metrô entra no itinerário e no catálogo; trem e barcas trabalham com grade de horários e estimativa, identificadas como estimativa, nunca como GPS medido.
- **Rotas multimodais:** cálculo de rota com até duas baldeações, combinando os modais e o trecho a pé.
- **Radar e Rotinas:** sessões de espera em uma parada, programações recorrentes e notificações push; é a base das rotinas de viagem do aplicativo.
- **Conta opcional:** login privado e senha, sem e-mail, nome ou telefone. Com conta, favoritos sincronizam entre aparelhos e a pessoa pode avaliar linhas e paradas, comentar e montar o perfil público.
- **Avisos e reportes:** avisos do aplicativo, anúncio de atualização, reportes dos usuários e moderação graduada de avaliações, comentários e perfis.
- **Frequência e movimento Jaé:** intervalo observado das linhas ao lado do movimento de embarques do Jaé. Movimento descreve embarques; não é lotação medida e a API não o apresenta como "cheio".
- **ETA em sombra:** medições de qualidade da previsão de chegada rodam em segundo plano, sem mudar o ETA exibido, para decidir com dados antes de trocar a previsão.
- **Administração:** endpoints do painel para estrutura, tarifas, fontes, ETA shadow, avisos, reportes, contas e moderação, separados no documento `admin` do Swagger.

## Arquitetura

Monólito modular em um único processo: controllers, workers de aquisição e serviços compartilham a mesma aplicação ASP.NET Core. Isso mantém a operação simples em um servidor pequeno, sem abrir mão da separação interna por camadas.

```mermaid
flowchart LR
    App[Aplicativo NoPonto] -->|HTTP e SignalR| API
    Site[Site] -->|HTTP| API
    Painel[Painel administrativo] -->|HTTP com chave de admin| API

    subgraph API["NoPonto Backend - ASP.NET Core .NET 9"]
        Controllers[Controllers e hub GPS]
        Servicos[Serviços de aplicação]
        Workers[Workers de aquisição e medição]
        Controllers --> Servicos
        Workers --> Servicos
    end

    Servicos --> PG[("PostgreSQL + PostGIS")]
    Servicos --> Redis[(Redis)]
    Workers --> Fontes[Fontes externas de transporte]
```

As fontes externas alimentam o estado operacional; o banco guarda o que é durável (catálogo, conta, avaliações, agregados de medição) e o Redis guarda o estado efêmero (posições recentes, sessões e caches).

```mermaid
flowchart TD
    GTFS[GTFS-RT ônibus e BRT] --> Aquisicao[Aquisição e normalização]
    ITS[ITS Centralizada] -->|fallback e complemento| Aquisicao
    VLT[VLT em tempo real] --> Aquisicao
    Aquisicao --> Matching[Matching no PostGIS e viagem operacional]
    Matching --> Redis[("Redis: estado operacional")]
    Matching --> Publicacao[HTTP e hub SignalR para o aplicativo]
    Matching --> Sombra[ETA shadow e fusão de fontes em sombra]
    Sombra --> Agregados[("PostgreSQL: agregados de medição")]
    Grades[Grades de trem e barcas] --> Estimativa[Estimativa identificada como estimativa]
    Catalogo[GTFS estrutural e curadoria] --> PG[("PostgreSQL + PostGIS: catálogo")]
    Jae[Embarques Jaé] --> Movimento[Perfil de movimento por linha e horário]
    Movimento --> PG
```

Regras que valem para qualquer fonte:

- Ônibus e BRT têm o GTFS-RT como fonte principal e a ITS Centralizada como fallback configurável.
- Trem e barcas são grade e estimativa; a saúde dessas fontes não é julgada como a de uma fonte de GPS.
- Medição em sombra (ETA shadow, fusão de fontes) nunca alimenta a exibição, o Radar ou a previsão mostrada ao usuário. Ela existe para provar, com dados, se uma troca vale a pena.
- Dado que não prova lotação é chamado de movimento, nunca de lotação.

## Stack

| Peça | Uso |
| --- | --- |
| C# / ASP.NET Core (.NET 9) | API HTTP, hub SignalR e workers |
| Entity Framework Core 9 + Npgsql | Persistência e migrations |
| PostgreSQL + PostGIS | Dados duráveis e consultas geoespaciais |
| NetTopologySuite | Geometrias de linhas, paradas e traçados |
| Redis (StackExchange.Redis) | Estado operacional efêmero e cache |
| Swashbuckle | Documentação OpenAPI/Swagger |
| xUnit | Testes, no mesmo projeto da API |
| Docker e GitHub Actions | Imagem, CI offline, publicação e deploy |

As versões exatas dos pacotes estão em `NoPonto/NoPonto.csproj`, que é a referência; este README não duplica a lista para não desatualizar.

## Estrutura do repositório

| Caminho | Responsabilidade |
| --- | --- |
| `NoPonto/1-API` | Controllers, hub GPS, middlewares, segurança e organização do Swagger |
| `NoPonto/2-Application` | Serviços, workers, aquisição de GPS, rotas, Radar, ETA e regras de negócio |
| `NoPonto/3-Domain` | Entidades de domínio |
| `NoPonto/4-Data` | Persistência, repositórios, Redis e consultas PostGIS |
| `NoPonto/5-Testes` | Testes xUnit, incluindo integração |
| `NoPonto/Migrations` | Evolução do schema do banco |
| `NoPonto/historico` | Registro diário das alterações efetivas |
| `tools/` | Ferramentas de auditoria, medição e validação |
| `.ci/` | Seleção e verificação dos testes offline do CI |
| `.deploy/` | Scripts de deploy e de promoção de configuração |

Nem todo arquivo em disco está compilado: o `NoPonto.csproj` exclui superfícies adiadas e código legado dependente do modelo antigo. Para saber o que a API realmente expõe, consulte o Swagger gerado, não só os nomes dos arquivos.

## Como rodar localmente

Pré-requisitos: SDK do .NET 9, PostgreSQL com PostGIS e Redis, todos em instâncias locais e descartáveis. Nunca aponte o desenvolvimento para o banco, o Redis ou as credenciais de produção.

A configuração parte de `NoPonto/.env.local.example`, sem copiar valores reais para o Git. A aplicação carrega o `.env` do diretório de execução sem sobrescrever variáveis já definidas no ambiente. As variáveis essenciais são `POSTGRES_HOST`, `POSTGRES_PORT`, `POSTGRES_DB`, `POSTGRES_USER`, `POSTGRES_PASSWORD`, `REDIS_HOST` e `REDIS_PORT`; origens de CORS (`CORS__ORIGINS__*`), provedores de GPS, opções de trem e Radar/FCM entram conforme os módulos que você for exercitar.

```sh
cd NoPonto
dotnet restore NoPonto.csproj
dotnet run --project NoPonto.csproj
```

Pelo perfil `http` do `Properties/launchSettings.json`, a API sobe em `http://localhost:5166` e a documentação fica em `http://localhost:5166/swagger`, com dois documentos: **NoPonto API v1** (uso do aplicativo) e **NoPonto Admin API v1** (painel). As seções de cada documento são organizadas em `NoPonto/1-API/SwaggerGroups.cs`.

Atenção ao startup: em `Development`, as migrations são aplicadas automaticamente no banco configurado; nos demais ambientes, migration pendente bloqueia a subida. Confira os destinos antes de iniciar. Conforme a configuração, os workers também consultam as fontes externas de transporte.

## Testes

Os testes xUnit vivem em `NoPonto/5-Testes`, dentro do mesmo projeto. Para rodar uma classe específica:

```sh
dotnet test NoPonto/NoPonto.csproj --filter "FullyQualifiedName~SwaggerGroupsTests"
```

Parte da suíte é de integração e exige PostgreSQL/PostGIS ou Redis descartáveis. O CI não roda a suíte inteira: ele executa a seleção offline declarada em `.ci/offline-tests.json`, sem rede, e verifica o resultado com `.ci/offline_tests.py`. Ao adicionar um teste que deve rodar no CI, inclua a classe nessa lista.

## Segurança e privacidade

- A conta é opcional e guarda o mínimo: login privado e senha com hash forte, sem e-mail, nome, telefone ou localização precisa. O nome de exibição é um campo separado e o login nunca vira identidade pública.
- Os endpoints administrativos exigem a chave de admin no header `X-Admin-Key`, com falha fechada quando a chave não está configurada. A chave vive só no ambiente do servidor; segredo não entra no Git nem em conversa.
- Há rate limiting, CORS restrito às origens configuradas, cabeçalhos de segurança e PostgreSQL e Redis fora da exposição pública no servidor.
- Reportes não têm campo de contato e diagnósticos não carregam localização nem linhas observadas.
- O login do painel e a chave de admin da API são credenciais diferentes, com limites de tentativa próprios.

## CI e deploy

O workflow `.github/workflows/deploy.yml` valida pull requests e pushes para `main` com a suíte offline. Em push para `main`, publica a imagem `linux/amd64` no GHCR e, quando o deploy está habilitado nas variáveis do repositório, implanta no servidor com os scripts de `.deploy/`, incluindo backup antes de migration e rollback previsto. Migration aditiva aplica automaticamente no deploy; migration destrutiva só entra com liberação explícita em `NoPonto/migrations-liberadas.txt`, no mesmo PR.

Mesclar na `main` pode, portanto, publicar imagem e implantar. Confira o estado do deploy antes de enviar alterações e não trate "imagem publicada" como "deploy concluído".

## Limitações honestas

- A qualidade de posições e previsões depende das fontes externas, da idade dos dados e da configuração; fonte fora do ar degrada a informação, e a API expõe a saúde das fontes em `/health/fontes` em vez de fingir normalidade.
- Trem e barcas são estimativas por grade. Metrô é itinerário e catálogo, sem posição em tempo real.
- O movimento Jaé depende da janela de coleta importada; fora dela, o dado fica velho e deve ser lido como histórico, não como retrato do momento.
- O ETA exibido continua sendo o atual enquanto as medições em sombra não provarem uma troca melhor.
- O servidor de produção é pequeno de propósito; coleta e histórico têm tetos e retenção definidos para caber nele.
- Testes offline provam comportamento do código, não comportamento em produção nem em aparelho físico.

## Repositórios do NoPonto

- [noponto-frontend](https://github.com/UVAEstudantes/noponto-frontend) — aplicativo móvel.
- [noponto-website](https://github.com/UVAEstudantes/noponto-website) — site oficial.
- [adm-noponto](https://github.com/UVAEstudantes/adm-noponto) — painel administrativo.
- [noponto-scripts](https://github.com/UVAEstudantes/noponto-scripts) — ferramentas de dados: linhas GTFS, Jaé, POIs e importações controladas.
- [noponto-ml](https://github.com/UVAEstudantes/noponto-ml) — experimentos de machine learning para ETA.
- [noponto-docs](https://github.com/UVAEstudantes/noponto-docs) — documentação técnica, auditorias e evidências.
