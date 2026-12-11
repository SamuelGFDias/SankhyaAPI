# Migração entre versões

## Roteiro (vale para qualquer par de versões)

1. **Versão instalada (V1)**: o `Version` do `PackageReference Include="SankhyaAPI.Client"` no `.csproj`.
2. **Versão alvo (V2)**: a pedida, ou a mais recente publicada. Se o restore der NU1102, siga o `SKILL.md` ("Primeiro passo"): não troque de alvo sem confirmar com o usuário.
3. **Ler o CHANGELOG da V2.** Restaure a V2 (`dotnet add package SankhyaAPI.Client --version V2`, ou edite o csproj e rode `dotnet restore`) e abra `~/.nuget/packages/sankhyaapi.client/V2/CHANGELOG.md`. Sem a pasta, use https://github.com/SamuelGFDias/SankhyaAPI/blob/main/CHANGELOG.md.
4. Leia **todas as seções entre V1 (exclusive) e V2 (inclusive)**. Monte uma lista com:
   - quebras de API: o que não compila mais;
   - mudanças de comportamento, marcadas com ⚠ ou nas seções "Mudanças de comportamento": compilam, mas fazem outra coisa;
   - correções que permitem remover contornos do código do usuário;
   - novidades úteis para o código do usuário.
   **Ao atravessar a 6.0**, leia também a seção "Mudanças de comportamento" de `~/.nuget/packages/sankhyaapi.client/V2/docs/migracao-6.0.md`: ela é a lista completa.
5. Mostre a lista ao usuário antes de mexer no código, com o impacto em cada arquivo do projeto dele (procure os usos com `grep`).
6. Migre, compile e rode os testes. Os analisadores SNK do pacote acusam boa parte dos problemas de mapa, e o SNK005 acusa SQL cru concatenado (trate como erro).
7. Revise as mudanças de comportamento uma a uma: são as que o compilador não pega.

## Dentro da 6.x

| Versão | O que o código do usuário precisa olhar |
|---|---|
| 6.0.1 | ⚠ timeout (do cliente ou HTTP 504) **não é mais repetido**, nem no login; no `Shared`, a sessão do timeout é descartada. Correção: SQL cru (`QueryRawAsync<T>` etc.) com modelo que tem `[Key]` voltou a funcionar, então contornos com modelo de linha separado podem sair. |
| 6.1.0 | Aviso automático de índice faltando em exclusão lenta (`MissingIndexWarnings`, ligado; desligue se o log incomodar) e `client.Diagnostics.FindMissingForeignKeyIndexesAsync`. Não roda com sessão explícita aberta. |
| 6.2.0 | `client.Session.BeginSessionAsync()` (`using SankhyaAPI.Client.Session;`): troque `LoginAsync` + `LogoutAsync` em `finally` por `await using`. |
| 6.3.0 | Novos serviços: `client.Notes`, `client.Actions`, `client.Dictionary`, `client.Flow`, `client.Datasets`, relatórios (`ListAsync`, `GetParametersAsync`, `ListForRecordAsync`, `GenerateForRecordsAsync`) e `Sql.QueryWithParametersAsync`. ⚠ `status="2"` deixa de lançar (é sucesso com mensagem); relatório sem linhas vira `NotFound`; recusa de `CACSP`/faturamento/liberação vira `BusinessRule`. Quem gravava item de nota por contorno pode passar para `client.Notes.SaveItemAsync`. |
| 6.2.1 | Só o pacote de testes: `WithLoginSequence` sem corrida em logins paralelos, `WithDelay(servico, atraso, linhas...)` e comentários XML. Nada muda no código de produção. |

## 5.x → 6.0 (quebra de API, sem camada de compatibilidade)

A última 5.x publicada no nuget.org é a **5.1.0**. O CHANGELOG tem uma seção 5.2.0: quem vem da 5.1.0 também precisa lê-la, porque as mudanças dela (como o resultado cortado em 5000 linhas passar a lançar) chegam junto com a 6.0. Os exemplos "5.x" do guia com `FindPageAsync` e `Parameter` não existem na 5.1.0.

O guia completo está em `~/.nuget/packages/sankhyaapi.client/{V2}/docs/migracao-6.0.md`, funcionalidade por funcionalidade. Resumo do que muda no código do usuário:

| 5.x | 6.0 |
|---|---|
| `class XService : BaseService<T>` com construtor `(baseUrl, user, password, entityName)` | `ISankhyaRepository<T>` (injetado ou `sankhya.Repository<T>()`). O serviço do usuário recebe o repositório em vez de herdar. |
| `AddSankhyaClient()` + `SankhyaClientSettings` | `services.AddSankhya(o => ...).AddEntity<T, TMap>()` / `.AddRepository<T>()` |
| `new XService(url, u, p)` fora de DI | `SankhyaClient.Create(new SankhyaClientOptions { ... })` + `await using` |
| `SessionService.LoginSankhya/LogoutSankhya` | `sankhya.Session.LoginAsync()/LogoutAsync()`, ou `BeginSessionAsync()` (6.2.0+) |
| `QueryRawAsync<T>(string)` / `QueryAsDictionaryAsync(string)` no serviço | `ISankhyaSql.QueryRawAsync<T>($"...")` / `QueryAsDictionaryAsync($"...")` (interpolação com escape). Em SQL quebrado com `+`, todas as partes precisam ser `$"..."`. |
| `RelatorioService.GerarRelatorio` + `ObterRelatorio` | `ISankhyaReports.GenerateAsync(codigo, parametros)` |
| `Envelopes.Parametro(classe, nome, valor)` | ⚠ `Reports.ReportParameter(nome, classe, valor)`: **a ordem mudou e a antiga compila** (três `string`). Confira cada chamada. |
| `DeleteAsync(List<T>)` | `DeleteManyAsync(IEnumerable<T>)` |
| `Envelopes.Parameter` | `Repositories.Parameter` (mesmas fábricas `Texto/Inteiro/Decimal/Data/DataHora`) |
| `MetaData.NullableState<T>` mutável | `Mapping.NullableState<T>` imutável (`Set`, `Clear()`, `Unset`) |
| `Extensions.KeyAttribute`, modelos herdando `SankhyaModelBase` | `Mapping.KeyAttribute`; `SankhyaModelBase` saiu; nome da entidade em `[SankhyaEntity("...")]` |
| `entidade.JsonSerialize()` | `JsonSerializer.Serialize(entidade)`; sem camelCase por padrão (passe `JsonNamingPolicy.CamelCase` se o consumidor depende) |
| `catch (HttpRequestException)` | `catch (SankhyaTransportException)` |
| comparar `ex.Message` | `ex.Kind` / `ex.SuggestedHttpStatus` / `SankhyaBusinessRuleException` |
| `using` antigos | `SankhyaAPI.Client.Repositories`, `.Sql`, `.Reports`, `.Exceptions`, `.Mapping`, `.Configuration` (lista no `SKILL.md`) |

**Mudanças de comportamento que não dão erro de compilação** (revise; a lista completa está no guia):
- A sessão é compartilhada por padrão (um pool). Antes era login e logout por operação; para o comportamento antigo, use `SessionMode.PerOperation`.
- Update de chave inexistente lança `SankhyaNotFoundException`. Antes, o Sankhya criava o registro; para manter isso, use `VerifyExistenceOnUpdate = false` (vale para todos os updates do cliente).
- `UpdateAsync(entidade)` sem `Track` e sem `NullableState` no modelo lança `InvalidOperationException`.
- O timeout é de 100 s por tentativa (antes, 1 dia). Leituras são repetidas em falha transitória (5xx, conexão), não em timeout (6.0.1).
- A mensagem de erro não tem mais o prefixo `SNK Error:`: um `catch` que procurava o prefixo compila e deixa de casar.
- `BaseUrl` precisa terminar em `/mge` e usar https (salvo `AllowHttp`): senão a aplicação cai na subida.
- Acima de 5000 linhas, o SQL cru lança `SankhyaTruncatedResultException` (até a 5.1.0, devolvia as 5000 como se fossem tudo).
- Datas e números são convertidos sem depender da cultura da máquina (na 5.x, `05/03/2026` podia virar 3 de maio).
- No dicionário do SQL, inteiros voltam como `long`.
- `includePresentationFields` só é pedido quando o mapa tem campo de apresentação.

Caminho sugerido para migrar um serviço 5.x:
1. Troque a herança de `BaseService<T>` por injeção de `ISankhyaRepository<T>`.
2. Mantenha os modelos com atributos, acrescentando `[SankhyaEntity("Nome")]`.
3. Registre com `AddRepository<T>()`.
4. Ajuste os `catch`.
5. Depois, se quiser, migre os modelos para o mapa fluente, um por vez: os dois caminhos convivem.
