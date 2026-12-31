# Operações

```csharp
using SankhyaAPI.Client;
using SankhyaAPI.Client.Exceptions;     // SankhyaException e subclasses
using SankhyaAPI.Client.Mapping;        // NullableState<T>
using SankhyaAPI.Client.Repositories;   // ISankhyaRepository<T>, Parameter, SankhyaPage<T>
using SankhyaAPI.Client.Reports;        // ISankhyaReports, ReportParameter, SankhyaReportFile
using SankhyaAPI.Client.Session;        // BeginSessionAsync, SankhyaSessionScope (6.2.0+)
using SankhyaAPI.Client.Sql;            // ISankhyaSql, SankhyaSql, SankhyaRows<T>
```

Com DI, injete `ISankhyaRepository<T>`, `ISankhyaSql` e `ISankhyaReports`. Sem DI, tudo sai do cliente: `sankhya.Repository<T>()`, `sankhya.Sql`, `sankhya.Reports`, `sankhya.Session`.

Todos os métodos aceitam `CancellationToken` (último parâmetro, opcional).

## CRUD (`ISankhyaRepository<T>`)

```csharp
var produtos = sankhya.Repository<Produto>();          // ou injete ISankhyaRepository<Produto>

Produto? criado = await produtos.CreateAsync(produto);  // a chave auto-numerada é preenchida em `produto`
List<Produto> lote = await produtos.CreateManyAsync(lista);   // uma chamada só
await produtos.DeleteAsync(produto);                    // pela chave (simples ou composta)
await produtos.DeleteManyAsync(lista);
Produto? um = await produtos.GetAsync([10L]);           // null se a chave não existe
ItemNota? item = await itens.GetAsync([nunota, sequencia]);   // chave composta: valores na ordem das chamadas Key(...) do mapa
```

Validações antes de chamar o servidor: chave auto-numerada preenchida no insert, chave não numerada vazia no insert e chave vazia em update ou delete lançam `ArgumentException`/`ArgumentNullException`.

## Update parcial

O update manda só o que for pedido. Há três modos:

```csharp
// 1. Campos explícitos (padrão recomendado)
await produtos.UpdateAsync(produto, u => u.Set(x => x.Descricao).Clear(x => x.Observacao));

// 2. Rastreamento: guarda uma cópia e manda só o que mudou (null vira apagar)
var p = produtos.Track((await produtos.GetAsync([10L]))!);
p.Descricao = "Novo";
await produtos.UpdateAsync(p);

// 3. NullableState<T> no modelo: Set vai, Clear apaga, UnSet não vai
await produtos.UpdateAsync(new Produto { CodProd = 10, DescrProd = "Novo", Obs = NullableState<string>.Clear() });

// Tudo (sobrescreve o que outros mudaram): só quando for isso mesmo
await produtos.UpdateAllAsync(produto);
```

`UpdateAsync(entidade)` sem `Track` e sem `NullableState` no modelo lança `InvalidOperationException`, de propósito. Antes de gravar, o pacote confere se a chave existe (`VerifyExistenceOnUpdate`), porque o Sankhya criaria o registro.

## Consultas

```csharp
// Filtro parametrizado: valores viram <parameter>, nunca SQL
List<Produto> ativos = await produtos.Query()
    .Where("this.ATIVO = ? AND this.CODGRUPOPROD = ?", true, codGrupo)
    .Where("this.DESCRPROD LIKE ?", busca + "%")          // várias chamadas = AND
    .OrderBy(x => x.CodProd)                              // coluna do mapa (sem texto livre)
    .ToListAsync();                                       // tudo em memória: cuidado com volume

await foreach (Produto p in produtos.Query().OrderBy(x => x.CodProd).StreamAsync())   // em blocos: até 500 por chamada pela chave (6.5.0+)
{ ... }

SankhyaPage<Produto> pagina = await produtos.Query().ToPageAsync(0);   // Items, Page, HasMoreResult; página começa em 0, até 50 registros (fixo)
Produto? primeiro = await produtos.Query().OrderByDescending(x => x.CodProd).FirstOrDefaultAsync();
```

Outras opções: `ModifiedSince(data)` (exige LOGTABOPER no Sankhya), `IgnoreCalculatedFields()`, `FileBasedPagination()`.

Também há `FindAsync(expr)`, `FindAsync(expr, [Parameter.Texto(..), Parameter.Inteiro(..), Parameter.Decimal(..), Parameter.Data(..), Parameter.DataHora(..)], orderBy)` e `FindPageAsync`.

Texto concatenado no `Where` ou no `FindAsync` compila sem aviso e chega ao servidor sem escape: o `?` é a única proteção. Bool vai como `S`/`N`.

**O loadRecords não tem limite de linhas**: `FindAsync("1 = 1")` numa tabela grande traz tudo. Para volume, use `StreamAsync`.

Tamanho da leitura:
- `ToPageAsync`/`FindPageAsync`: 50 por página, **fixo no Sankhya**. O número passado é o da página, não a quantidade.
- `StreamAsync` (6.5.0+): até 500 por chamada quando a chave do mapa é de inteiros e não há `OrderBy` ou ele só usa campos da chave. Com outra ordenação, chave de texto/data ou sem chave, 50 por página; aí, use ordenação estável.
- O mapa precisa ter a chave **completa** da entidade; com chave incompleta, o `StreamAsync` pode deixar registros de fora.
- Para escolher o tamanho: `sql.QueryPagedAsync` (`pageSize` de 1 a 5000).

## SQL cru (`ISankhyaSql`, executeQuery)

```csharp
// Interpolação direto na chamada: cada valor é escapado pelo tipo
var linhas = await sql.QueryRawAsync<ParceiroLinha>($"SELECT CODPARC, NOMEPARC FROM TGFPAR WHERE NOMEPARC LIKE {busca + "%"}");
var dicionario = await sql.QueryAsDictionaryAsync($"SELECT COUNT(*) AS N FROM TGFPRO WHERE CODGRUPOPROD = {codGrupo}");

SankhyaRows<ParceiroLinha> top = await sql.QueryTopAsync<ParceiroLinha>("SELECT CODPARC FROM TGFPAR", 100);  // até 4999, HasMore

await foreach (var l in sql.QueryPagedAsync<ParceiroLinha>("SELECT CODPARC FROM TGFPAR", "CODPARC", pageSize: 1000)) { ... }
```

Regras:
- Teto fixo de **5000 linhas**: acima disso, `QueryRawAsync`/`QueryAsDictionaryAsync` lançam `SankhyaTruncatedResultException`.
- `QueryPagedAsync` pede a ordenação à parte, e o SQL não pode ter `ORDER BY`.
- Só `SELECT`: o servidor recusa UPDATE, DELETE e INSERT. A checagem dele só olha o começo do texto (um lote `SELECT ...; outro comando` chega ao banco), então nunca monte SQL por concatenação: use a interpolação do `SankhyaSql`, que escapa os valores.
- Não guarde a interpolação numa `string` antes de passar: ela vira texto sem escape (SNK005). Ao quebrar o SQL com `+`, **todas** as partes precisam ser `$"..."`: uma parte `"..."` simples transforma o conjunto em `string`. Trate o SNK005 como erro (`<WarningsAsErrors>SNK005</WarningsAsErrors>`). `SankhyaSql.Raw("...")` serve para SQL fixo.
- O `orderBy` de `QueryPagedAsync` e nomes de coluna ou tabela não são escapados: fixos no código, nunca do usuário.
- O tipo da linha mapeia por `[XmlElement]`, pelo mapa registrado ou pelo nome da propriedade. No dicionário, inteiros voltam como `long`.

## Relatórios (`ISankhyaReports`)

```csharp
// 42 é o NURFE do relatório. ReportParameter(nome, classe, valor): nessa ordem.
await using SankhyaReportFile arquivo = await relatorios.GenerateAsync(42, [new ReportParameter("CODEMP", "java.math.BigDecimal", "1")]);
await arquivo.Content.CopyToAsync(destino);   // ContentType, Format, CanExport, CanSendByEmail
```

Numa API, devolva o stream sem `await using` (o framework descarta o stream depois de enviar) e dê um nome ao arquivo, que não vem do servidor:

```csharp
app.MapGet("/pedidos/{nunota:long}/espelho", async (long nunota, ISankhyaReports relatorios, CancellationToken ct) =>
{
    SankhyaReportFile arquivo = await relatorios.GenerateAsync(42, [new ReportParameter("NUNOTA", "java.math.BigDecimal", nunota.ToString())], ct);
    return Results.File(arquivo.Content, arquivo.ContentType, $"pedido-{nunota}.pdf");
});
```

Outros (6.3.0+): `ListAsync(termo)` (TSIRFE), `GetParametersAsync(nurfe)` (o que a tela pede; também valida sub-relatórios), `ListForRecordAsync(entidade, chave)` (relatórios da tela para o registro) e `GenerateForRecordsAsync(nurfe, [[new ReportKeyParameter("NUNOTA", "I", "123")]])`. Relatório sem linhas lança `Kind = NotFound`.

## Notas e pedidos (`ISankhyaNotes`, 6.3.0+)

Serviços da Central de Notas (módulo `mgecom`), com as regras da tela. Campos por nome (`TGFCAB`/`TGFITE`) num dicionário; datas em `DateOnly`.

```csharp
long nunota = await notas.CreateAsync(cabecalho, [item], cancellationToken: ct);   // TIPMOV vem da TOP
int seq = await notas.SaveItemAsync(nunota, item2, cancellationToken: ct);          // sem sequence = inclui
SankhyaNoteConfirmation c = await notas.ConfirmAsync(nunota, ct);
if (!c.Confirmed) { /* c.PendingReleases: liberação de limite; outro usuário decide (DecideReleaseAsync) */ }
SankhyaInvoiceResult f = await notas.InvoiceAsync([nunota], new SankhyaInvoiceRequest(topDestino, hoje, Series: "1"), ct);
await notas.DeleteAsync([f.Notes[0]], ct);           // não confirmada: permanente, pedido volta a pendente
await notas.CancelAsync([nunota], "motivo", ct);     // confirmada: vai para TGFCAN (NF-e autorizada: SEFAZ)
```

- Nenhuma operação de nota é repetida em falha de transporte; um timeout pode ter gravado. Confira no banco antes de repetir.
- Recusa de regra (TOP com numeração manual sem `NUMNOTA`, local sem permissão, estoque) chega como `SankhyaBusinessRuleException` com a mensagem do Sankhya.
- A baixa de título não está no pacote; `GetSettlementDataAsync` só lê o que a tela de baixa preenche.

## Botões de ação (`ISankhyaActions`, 6.3.0+)

`ListAsync(entidade)` lista os botões (`Id`, `Type`, `Parameters`). `ExecuteJavaAsync(id, request)` roda um botão Java (`RJ`) e devolve `SankhyaActionResult`: `Completed`/`Message` (sucesso; `Message` é o `setMensagemRetorno`), `Error` (sem exceção; `Message` sem o prefixo "Regra Personalizada", `Routine`) ou `Confirmation` (responda em `request.Confirmations[seq] = true` e execute de novo). A mensagem pode ter HTML com dado de usuário: mostre como texto. Mande só a chave nas linhas (o Java lê o resto do banco).

## Dicionário (`ISankhyaDictionary`, 6.3.0+)

`GetTableAsync("TGFCAB")` (entidades, com o nome do CRUD, e campos), `GetOptionsAsync("TGFCAB", "STATUSNOTA")` (valor → texto), `SearchTablesAsync("parceiro")`.

## Consulta com parâmetros (6.3.0+)

`sql.QueryWithParametersAsync("SELECT ... WHERE CODPARC = ? AND DTNEG >= ?", [SankhyaQueryParameter.Integer(10), SankhyaQueryParameter.Date(dia)])`: binds de verdade, sem teto de 5000 linhas, valores em texto. Só SELECT/WITH. Prefira a `SankhyaSql` interpolada quando quiser mapear para um modelo.

## Sankhya Flow (`ISankhyaFlow`, 6.3.0+)

`StartProcessAsync(codprn, valores)` → `ProcessInstanceId` e `NextTask`; `AssignTaskAsync(tarefa)` (pegar, quando é candidato), `SaveTaskFormAsync(tarefa, valores)`, `FinishTaskAsync(tarefa)` (próxima tarefa ou `null`), `CancelRequestAsync(instancia, observação, codusu)` (só quem abriu). O processo precisa estar publicado.

## Datasets e upload (`ISankhyaDatasets`, 6.3.0+)

`SaveAsync(new SankhyaDatasetSave(entidade, dataSetId, campos, registros))` e `RemoveAsync(entidade, chaves)` gravam pelo mecanismo das telas, para o que o CRUD genérico não grava. `UploadToSessionAsync(chave, bytes, nome)` guarda um arquivo na sessão para o próximo `save` com `$file.session.key{chave}`: use dentro de `BeginSessionAsync` e confira o resultado no banco.

## Anexos (`ISankhyaAttachments`, 6.4.0+)

`AddFileAsync(alvo, nome, bytes, descrição)`, `AddLinkAsync(alvo, url, descrição)`, `ListAsync(alvo)`, `DownloadAsync(anexo)` e `RemoveAsync(anexo)`. O alvo escolhe o mecanismo: `SankhyaAttachmentTarget.Note(nunota)` e `ServiceOrder(numos)` vão para a aba Anexos (`TSIATA`); `Entity("Entidade", chave...)`, `Financial`, `NoteItem` e `Contract` vão para o clipe "Anexos do Sistema" (`TSIANX`). Para saber qual uma tela usa, veja se ela mostra a aba Anexos (nota, OS) ou o clipe. Cada operação roda numa sessão só, então funciona no pool (`Shared`), sem sessão explícita. O Sankhya não confere se o registro existe: valide antes. Na aba Anexos a descrição é única no registro (até 50; repetida dá `DuplicateKey`).

## Sessão

- `Shared` (padrão): pool de até `MaxSessions` sessões reaproveitadas, uma operação por vez em cada. Sessão expirada é renovada e a operação repetida uma vez, o que é seguro: com status 3 o servidor não executou nada. O logout acontece no `DisposeAsync`.
- `PerOperation`: login e logout em cada operação.
- **Sessão explícita**: várias operações na mesma sessão, para jobs e rotinas curtas.

```csharp
// 6.2.0+: o logout acontece ao sair do bloco, inclusive com exceção
await using (SankhyaSessionScope escopo = await sankhya.Session.BeginSessionAsync(ct))
{
    await produtos.UpdateAsync(p1, u => u.Set(x => x.Descricao), ct);
    await produtos.UpdateAsync(p2, u => u.Set(x => x.Descricao), ct);
}   // escopo.Session.SessionId fica disponível dentro do bloco

// Antes da 6.2.0: LoginAsync + LogoutAsync num finally
await sankhya.Session.LoginAsync(ct);
try { /* operações */ }
finally { await sankhya.Session.LogoutAsync(ct); }
```

⚠ A sessão explícita é **do cliente, não do fluxo**: enquanto estiver aberta, todas as operações de todas as threads passam por ela, **uma por vez**, em qualquer modo. Com DI o cliente é singleton, então uma requisição que abre a sessão serializa a API inteira, e o logout de uma encerra a sessão que as outras estão usando. Não use em API web nem em serviço concorrente (nem no startup, nem por requisição). Não aninhe escopos: o descarte do interno encerra a sessão. Depois de um timeout, a sessão explícita continua a mesma (no `Shared`, o pool descarta e troca).

## Serviço que o pacote não cobre

Para chamar um serviço de **dados** do `service.sbr` que o pacote não encapsula. Não é caminho para criar customização no Sankhya (botão, evento, tela): isso está fora do escopo do pacote.

```csharp
SankhyaXmlResponse r = await sankhya.Session.ExecuteAsync((id, ct) =>
    sankhya.Transport.SendXmlAsync("Servico.metodo", [new XElement("campo", "valor")], id, idempotent: false, ct));
```

Serviço de outro módulo vai com o prefixo (6.3.0+): `"mgecom@CACSP.confirmarNota"`, `"workflow@ListaTarefaSP.finishTask"` (sem ele: "Nenhum provedor foi encontrado"). `status="2"` é sucesso com mensagem (`r.Message`).

## Exclusão lenta e índices

Exclusão que estoura o timeout costuma ser FK sem índice na tabela filha: o banco varre a filha inteira para cada exclusão (e espera os locks dela). O timeout não cancela nada: a exclusão termina no servidor.

- (6.1.0+) O pacote avisa sozinho (`Warning` com o `CREATE INDEX`) quando um delete passa de `SlowDeleteThreshold` ou estoura o tempo (`MissingIndexWarnings`, ligado por padrão). Só aparece se houver logger (fora de DI, passe o `ILoggerFactory` no `SankhyaClient.Create`), só considera filhas com 10 mil linhas ou mais e **não roda com sessão explícita aberta** (a consulta iria na mesma sessão do delete): nesse caso, use o método sob demanda.
- Depois de um timeout, confira se o registro foi excluído antes de repetir: a exclusão segue no servidor.
- Sob demanda: `await client.Diagnostics.FindMissingForeignKeyIndexesAsync("Contato")` devolve `SankhyaIndexSuggestion` (filha, colunas, linhas, `CreateIndexSql`), da filha maior para a menor. Aceita entidade ou tabela. Só SQL Server (`NotSupportedException` no Oracle).
- Recomende revisar com o DBA e preferir tabelas `AD_`; não crie índice pelo pacote.
