---
name: sankhyaapi-client
description: Guia de uso do pacote NuGet SankhyaAPI.Client (integração .NET com o ERP Sankhya) — setup inicial com ou sem injeção de dependência, mapeamento de entidades (mapa fluente e atributos), CRUD com update parcial, consultas paginadas, SQL seguro, relatórios, notas e pedidos (incluir, confirmar, faturar, cancelar), botões de ação, dicionário de dados, Sankhya Flow, tratamento de erros tipados com status HTTP, testes com SankhyaAPI.Client.Testing e migração entre versões do pacote a partir do CHANGELOG. Use quando o usuário pedir para integrar com o Sankhya, configurar ou atualizar o SankhyaAPI.Client, mapear uma tabela/entidade do Sankhya, consultar ou gravar dados, tratar erros do Sankhya, escrever testes da integração ou migrar de uma versão anterior do pacote.
---

# SankhyaAPI.Client

Pacote .NET (net8.0 e net10.0) que fala com o `service.sbr` do Sankhya: sessão, CRUD de entidades (loadRecords, saveRecord, removeRecord), SQL (executeQuery e consulta com parâmetros), relatórios e, a partir da 6.3.0, notas e pedidos (Central de Notas), botões de ação, dicionário de dados, Sankhya Flow e datasets.

## Primeiro passo: descobrir a situação

1. **Versão instalada**: procure `PackageReference Include="SankhyaAPI.Client"` nos `.csproj` do projeto do usuário.
2. **Versão alvo**: a que o usuário pediu, ou a mais recente publicada (`dotnet package search SankhyaAPI.Client --exact-match`, ou `https://api.nuget.org/v3-flatcontainer/sankhyaapi.client/index.json`). A pasta `~/.nuget/packages/sankhyaapi.client/` só mostra o que já está em cache.
   - Se o restore falhar com **NU1102** (versão não encontrada): logo depois de um release o feed demora alguns minutos; rode `dotnet nuget locals http-cache --clear` e tente de novo. Se continuar, a versão não está publicada (o CHANGELOG do GitHub pode citar uma versão que ainda não chegou ao nuget.org). Diga ao usuário qual é a mais recente publicada e **não troque de alvo sem confirmar**.
3. Escolha o roteiro:

| Situação | Leia |
|---|---|
| Sem o pacote, integração nova | [`references/setup.md`](references/setup.md) e, para cada tabela, [`references/mapeamento.md`](references/mapeamento.md) |
| Pacote instalado em versão anterior à alvo | [`references/migracao.md`](references/migracao.md): **sempre** leia o CHANGELOG entre as duas versões antes de mudar código |
| Gravar, consultar, SQL, relatório, nota/pedido, anexo, botão de ação, dicionário, Flow | [`references/operacoes.md`](references/operacoes.md) |
| Tratar erro, devolver status HTTP, regra de negócio em trigger | [`references/erros.md`](references/erros.md) |
| Testar a integração sem Sankhya real | [`references/testes.md`](references/testes.md) |

**Fora do escopo do pacote**: criar ou alterar customizações dentro do Sankhya (botão de ação, evento programável, ação agendada, tela, dashboard, componente de BI, relatório). O pacote só consome serviços e dados: **executar** um botão de ação existente (`client.Actions.ExecuteJavaAsync`) e gerar um relatório existente estão no escopo; criar o botão ou o relatório não. Diga isso ao usuário e use a skill de customização (`sankhya`, se estiver instalada). Não tente fazer pelo `Transport`.

## Onde estão as fontes de verdade

Com o pacote restaurado, a pasta da versão traz tudo (troque `{versao}`):

- `~/.nuget/packages/sankhyaapi.client/{versao}/CHANGELOG.md`: o que mudou em cada versão, com as mudanças de comportamento marcadas com ⚠.
- `~/.nuget/packages/sankhyaapi.client/{versao}/docs/migracao-6.0.md`: guia 5.x → 6.0, funcionalidade por funcionalidade.
- `~/.nuget/packages/sankhyaapi.client/{versao}/README.md`: referência completa da API.
- `~/.nuget/packages/sankhyaapi.client/{versao}/lib/net8.0/SankhyaAPI.Client.xml`: comentários XML de cada membro público.

Sem acesso à pasta, use o repositório: https://github.com/SamuelGFDias/SankhyaAPI (arquivos `CHANGELOG.md`, `README.md`, `docs/`).

Nesta skill, prefira o que está nesses arquivos ao que você lembra: a API muda entre versões e o CHANGELOG da versão instalada é quem manda.

## Regras que valem sempre

- **Credenciais** vêm de user-secrets, variável de ambiente ou cofre. Nunca escreva senha em código, `appsettings.json` versionado, log ou chat.
- **URL base** termina em `/mge` (por exemplo `https://erp.empresa.com.br/mge`), com https. `AllowHttp` só em desenvolvimento.
- **Valor vindo do usuário** nunca é concatenado em expressão ou SQL: use `Query().Where("... ?", valor)`, `FindAsync(expr, [Parameter...])` ou `SankhyaSql` interpolado. O compilador **não** protege por você: o SNK005 é só aviso e só cobre SQL cru; `Where`/`FindAsync` com texto concatenado compilam sem alerta nenhum. Nome de coluna, tabela e `orderBy` não são escapados: nunca venham do usuário (escolha de uma lista fixa no código). Em `LIKE`, `%` e `_` digitados pelo usuário continuam valendo como curinga.
- **Um cliente por aplicação**: `AddSankhya` registra singleton. Fora de DI, crie um `SankhyaClient` e descarte com `await using`.
- **Sessão explícita (`LoginAsync`/`BeginSessionAsync`) é global ao cliente** e serializa todas as operações, de todas as threads. Não use em API web nem em serviço concorrente: deixe o pool do modo `Shared` (ver [`references/operacoes.md`](references/operacoes.md#sessão)).
- **Namespaces**: o pacote divide os tipos em `SankhyaAPI.Client` (cliente, `AddSankhya`), `.Configuration` (opções, `SessionMode`), `.Mapping` (mapas, atributos, `NullableState<T>`), `.Repositories` (`ISankhyaRepository<T>`, `Parameter`, `SankhyaPage<T>`), `.Sql` (`ISankhyaSql`, `SankhyaSql`, `SankhyaRows<T>`), `.Reports` (`ISankhyaReports`, `ReportParameter`, `SankhyaReportFile`), `.Notes` (`ISankhyaNotes`), `.Actions` (`ISankhyaActions`), `.Dictionary` (`ISankhyaDictionary`), `.Flow` (`ISankhyaFlow`), `.Datasets` (`ISankhyaDatasets`), `.Attachments` (`ISankhyaAttachments`, `SankhyaAttachmentTarget`), `.Exceptions`, `.Session` (`BeginSessionAsync`, `SankhyaSessionScope`), `.Diagnostics` e `.Testing` (pacote de testes).
- **Trate erro por `ex.Kind`**, nunca por texto da mensagem.

## Armadilhas do Sankhya que o pacote já cobre (e que o usuário precisa saber)

- O saveRecord **cria** o registro quando a chave do update não existe (upsert). O pacote confere antes e lança `SankhyaNotFoundException`, pela opção `VerifyExistenceOnUpdate`, que vem ligada.
- O executeQuery corta em **5000 linhas**. O pacote lança `SankhyaTruncatedResultException`; para mais linhas, use `QueryPagedAsync`.
- A página do loadRecords é de **50 registros, fixa no Sankhya** (`ToPageAsync`, `FindPageAsync`). Para ler muito, use `StreamAsync` (até 500 por chamada pela chave, 6.5.0+) ou `QueryPagedAsync` (até 5000).
- O Sankhya recusa duas requisições simultâneas na mesma sessão. O pacote usa um pool de sessões (`MaxSessions`, padrão 4).
- Itens de nota (`ItemNota`/TGFITE) não aceitam inclusão pelo CRUD genérico (limite conhecido). O servidor recusa sem mensagem, e o pacote lança `Unknown` com a explicação. A partir da 6.3.0, grave nota e item por `client.Notes` (serviços da Central de Notas), que aplica as regras da tela.
- `client.Notes.ConfirmAsync`: o servidor responde sucesso também quando a confirmação fica presa numa liberação de limite. Confira `Confirmed` e `PendingReleases`, nunca só a ausência de exceção.
- `status="2"` é sucesso com mensagem (6.3.0+): um botão de ação com `setMensagemRetorno` não é erro. Leitura, update e triggers do item funcionam. Gravação recusada sem mensagem costuma ser campo obrigatório no dicionário (`TDDPCO.requerido`) que não foi enviado (ver `references/setup.md`).
- Anexos (6.4.0+): nota e OS guardam na aba Anexos (`TSIATA`); as demais telas, no clipe (`TSIANX`). Use o alvo certo em `SankhyaAttachmentTarget`, senão o anexo não aparece na tela. O servidor aceita anexo de registro que não existe.
- `ModifiedSince` exige o parâmetro `LOGTABOPER` habilitado no Sankhya.
- O servidor não valida tudo: data inválida e opção fora da lista podem ser gravadas. Valide no domínio.
