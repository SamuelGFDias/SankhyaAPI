# Changelog

## 6.5.0

### Novidades

- **`Query().StreamAsync()` lê até 500 registros por chamada, em vez de 50**, quando a chave do mapa é de números inteiros e a ordenação é pela chave (ou não há `OrderBy`). O Sankhya não deixa escolher o tamanho da página do `offsetPage`; sem ele, corta em 500, e o pacote pede a continuação pela chave (`this.CHAVE > ?`, também com chave composta). Na homologação, 10.081 cidades saem em 21 chamadas, e não em 202. Leituras simultâneas funcionam, e incluir ou excluir registros durante a leitura não repete nem pula os outros.

### Mudanças de comportamento

- ⚠ **`StreamAsync` sem `OrderBy` passa a vir na ordem da chave**, quando ela é de números inteiros. Antes, a ordem era a que o servidor devolvesse.
- ⚠ **O mapa precisa declarar a chave completa da entidade para o `StreamAsync`.** Quando o pacote vê chave repetida ou vazia, volta sozinho para as páginas de 50, mas uma repetição exatamente na divisa de dois blocos não é percebida.
- **`SankhyaAPI.Client.Testing`:** `WithPage` atende também a leitura pela chave (sem `offsetPage`): as páginas saem em sequência, uma por chamada. Teste que confere `offsetPage` no corpo de um `StreamAsync` precisa mudar.

### Documentação

- `docs/sankhya-protocolo.md`: tamanho de página do loadRecords, corte de 500 e por que o pacote não usa `parallelLoader="true"`.

## 6.4.0

### Novidades

- **`client.Attachments` (`ISankhyaAttachments`): anexos de registros**, nos dois mecanismos do Sankhya, verificados na homologação: a aba Anexos da nota/pedido e da Ordem de Serviço (`TSIATA`: `uploadAnexo.mge`, `Attach.load/save/remove`, `AnexosSP.carregaAnexo`) e o clipe "Anexos do Sistema" das demais telas (`TSIANX`: `sessionUpload.mge` com `fitem`, `AnexoSistemaSP.salvar/baixar/excluir`). `AddFileAsync`, `AddLinkAsync`, `ListAsync`, `DownloadAsync` e `RemoveAsync`; o alvo vem de `SankhyaAttachmentTarget` (`Note`, `ServiceOrder`, `Record`, `Entity`, `Financial`, `NoteItem`, `Contract`). Registrado no `AddSankhya`.
- **`SankhyaAPI.Client.Testing`:** `WithAttachmentUploadPage` (página `uploadAnexo.mge`, com ou sem recusa) e `WithFileDownload` (`visualizadorArquivos.mge` por chave).

### Mudanças de comportamento

- ⚠ **`Datasets.UploadToSessionAsync` manda o multipart em ISO-8859-1**, como o servidor lê. Antes, um nome de arquivo acentuado ia codificado (`=?utf-8?B?...?=`) e era gravado assim; caractere fora do ISO-8859-1 agora vira `?`.

## 6.3.0

### Novidades

Serviços do Sankhya além do CRUD, com os corpos verificados na homologação (capturados das telas e documentados no repositório do agente sankhya-ai, `docs/api/`):

- **`client.Notes` (`ISankhyaNotes`): notas e pedidos pela Central de Notas** (`CACSP`, módulo `mgecom`): `CreateAsync` (cabeçalho e itens numa chamada; `TIPMOV` lido da TOP), `UpdateHeaderAsync`, `SaveItemAsync` (inclui ou altera item, que o CRUD genérico não grava), `DeleteItemsAsync`, `ConfirmAsync` (com `Confirmed` lido do `STATUSNOTA`, avisos e liberações pendentes, porque o servidor responde sucesso também quando a confirmação fica presa numa liberação), `InvoiceAsync` (faturamento do Portal de Vendas/Compras), `DeleteAsync`, `CancelAsync`, `DecideReleaseAsync` (Liberação de Limites) e `GetSettlementDataAsync` (dados da tela de baixa).
- **`client.Actions` (`ISankhyaActions`): botões de ação.** `ListAsync` (botões da entidade, com os parâmetros que pedem) e `ExecuteJavaAsync` (rotina Java pelo código do botão, com parâmetros tipados, linhas, mestre e respostas a confirmações). Erro da rotina volta em `SankhyaActionResult.Kind = Error`, sem exceção.
- **`client.Dictionary` (`ISankhyaDictionary`): dicionário de dados.** Tabelas (`TDDTAB`), entidades (`TDDINS`), campos (`TDDCAM`) e opções de lista (`TDDOPC`).
- **`client.Flow` (`ISankhyaFlow`): Sankhya Flow em execução** (módulo `workflow`): iniciar processo, pegar/deixar tarefa, gravar o formulário da tarefa, concluir e cancelar solicitação.
- **`client.Datasets` (`ISankhyaDatasets`):** `DatasetSP.save`/`removeRecord` (gravação das telas) e upload de arquivo para a sessão (`sessionUpload.mge`).
- **Relatórios:** `Reports.ListAsync` (`TSIRFE`), `GetParametersAsync` (`requisitarParametros`), `ListForRecordAsync` (relatórios da tela para um registro) e `GenerateForRecordsAsync` (impressão a partir de registros, com `PK_<CAMPO>`).
- **`Sql.QueryWithParametersAsync`:** consulta com parâmetros de verdade (`?`) pelo `ExecQuerySP.execQuery`, sem o teto de 5000 linhas. Só `SELECT`/`WITH`.
- **Transporte:** `SendXmlAsync`/`SendJsonAsync` aceitam o prefixo de módulo (`mgecom@CACSP.confirmarNota`, `workflow@ListaTarefaSP.finishTask`) e chamam `/<modulo>/service.sbr` com a sessão em `mgeSession`. No JSON, o `tsError.tsErrorCode` passa a chegar à exceção.
- Os novos serviços ficam registrados no `AddSankhya` (`ISankhyaActions`, `ISankhyaDictionary`, `ISankhyaNotes`, `ISankhyaFlow`, `ISankhyaDatasets`).
- **`SankhyaAPI.Client.Testing`:** `WithModuleXml`, `WithJson` (com módulo, `statusMessage` e propriedades extras, como `clientEvents`) e `WithSessionUpload`.

### Mudanças de comportamento

- ⚠ **`status="2"` é sucesso com mensagem.** Antes, qualquer status diferente de 1 virava `SankhyaException`. O Sankhya usa 2 para "terminou, com mensagem" (por exemplo, `setMensagemRetorno` num botão de ação Java). A mensagem fica em `SankhyaXmlResponse.Message` (XML) e no `statusMessage` do documento (JSON).
- ⚠ **Classificação de erros:** relatório sem linhas ("Nenhuma página a apresentar", `CORE_E02500`) passa a `NotFound`; recusa sem erro técnico de `CACSP`, `SelecaoDocumentoSP` e `LiberacaoLimitesSP` passa a `BusinessRule` (antes, `Unknown`).
- `ISankhyaReports` e `ISankhyaSql` ganharam membros com implementação padrão (lançam `NotSupportedException`), para não quebrar quem implementa as interfaces.

## 6.2.1

### Correções

- **`SankhyaAPI.Client.Testing`: `WithLoginSequence` com logins em paralelo.** O estado de cenário do WireMock não é atômico, e dois logins simultâneos podiam receber o mesmo id. Agora um contador entrega um id por login (o último se repete).
- **`SankhyaAPI.Client.Testing`: `WithDelay(servico, atraso, linhas...)`.** Nova sobrecarga que atrasa uma resposta com registros. A versão sem linhas continua respondendo vazio e substituindo o que foi registrado antes (agora documentado).
- **`SankhyaAPI.Client.Testing` passa a trazer os comentários XML** (IntelliSense das assinaturas do fake).

### Documentação

- Skill `sankhyaapi-client` revisada a partir de quatro testes com agentes (integração do zero com e sem DI, migração 5.1.0 → 6.x e 6.0 → 6.2): `using` em todos os exemplos, escopo de sessão e o alerta de que a sessão explícita serializa o cliente inteiro, limites da proteção contra SQL injection (SNK005 é só aviso; `Where`/`FindAsync` e `orderBy` não são verificados), ação por tipo de erro, `IExceptionHandler` que não expõe detalhe técnico, relatório numa API, chave composta e tabela `AD_`, formato do fake (`WithQuery`, `WithEntities`, nomes de serviço), receita com `WebApplicationFactory`, limite de escopo (customização no Sankhya) e tratamento de NU1102.
- Migração: a seção 6.0.0 deste CHANGELOG ganhou a lista de mudanças de comportamento com ⚠; o guia `docs/migracao-6.0.md` acrescenta a ordem de `ReportParameter` (a antiga compila), o resultado cortado, as datas sem cultura e o JSON, e corrige a frase que dizia não haver analisadores.

## 6.2.0

### Novidades

- **`client.Session.BeginSessionAsync()`**: faz o login explícito e devolve um `SankhyaSessionScope` (`IAsyncDisposable`) que faz o logout ao ser descartado, para usar com `await using`. A sessão aberta fica em `escopo.Session`. O `LoginAsync`/`LogoutAsync` não mudam. O descarte encerra a sessão explícita do cliente mesmo que ela tenha sido aberta antes do escopo, então não aninhe escopos.

## 6.1.0

### Novidades

- **Aviso de índice faltando em exclusão lenta.** A exclusão de uma linha-pai confere cada FK que a referencia; sem índice na coluna da tabela filha, cada conferência varre a filha inteira e espera pelos locks dela. Quando um delete passa de `SlowDeleteThreshold` (padrão 10 s) ou estoura o tempo, o pacote consulta o catálogo do SQL Server em segundo plano, uma vez por entidade, e loga um `Warning` (`MissingIndex`) por FK sem índice em filha com 10 mil linhas ou mais, com o `CREATE INDEX` sugerido. Liga por padrão; desligue com `MissingIndexWarnings = false`. Só SQL Server.
- **`client.Diagnostics.FindMissingForeignKeyIndexesAsync(entidadeOuTabela)`** (`ISankhyaDiagnostics`, também registrado na injeção de dependência): lista as FKs sem índice que referenciam a tabela, da filha maior para a menor, com colunas (FK composta inclusive), linhas da filha e o comando sugerido (`SankhyaIndexSuggestion`). Resolve a entidade pela `TDDINS`.

## 6.0.1

### Correções

- **SQL cru com modelo que tem `[Key]`** (#52). `QueryRawAsync<T>`, `QueryTopAsync<T>` e `QueryPagedAsync<T>` lançavam `InvalidOperationException` ("A chave ... precisa corresponder a exatamente uma coluna") para qualquer modelo com `[Key]`, depois de executar o SQL. O mapa de linha só lê e agora não marca chave, então as entidades do CRUD também servem de linha, como na 5.x.
- ⚠ **Sessão em tempo esgotado ou cancelamento** (#53). O `Timeout` é do cliente, e o Sankhya continua executando a requisição até o fim (uma exclusão que estoura o tempo é confirmada no banco). Antes, a nova tentativa reenviava a mesma requisição na mesma sessão com a anterior em execução, o que o Sankhya recusa por concorrência, e a sessão voltava ao pool. Agora:
  - no modo `Shared`, a sessão de uma operação que estourou o tempo, foi cancelada pelo `CancellationToken`, recebeu HTTP 504 de um proxy ou foi recusada por concorrência é descartada do pool (logout sem esperar), e a próxima operação abre outra; a exceção é reconhecida também quando a operação do consumidor a embrulha. Uma falha com resposta do próprio Sankhya (HTTP 5xx, erro de negócio) continua devolvendo a sessão;
  - tempo esgotado (do cliente ou HTTP 504) deixa de ser falha transitória: não é repetido em nenhuma operação, nem no login, onde cada repetição podia deixar uma sessão órfã. O Sankhya recusa a mesma requisição repetida na sessão enquanto a primeira roda (constatado na homologação). HTTP 5xx e erro de conexão continuam com até `MaxRetries` novas tentativas. Quem dependia da repetição de leitura em timeout deve aumentar o `Timeout`.
  - limites documentados: a sessão explícita continua a mesma depois de um timeout, e `MaxSessions` não limita o trabalho que segue no servidor depois de um timeout.
  - novo log `SessionDiscarded` (aviso).

### Dependências

- `SankhyaAPI.Client.Testing`: referência direta a `Microsoft.AspNetCore.WebUtilities` 2.3.14, porque a 2.3.0 trazida pelo WireMock.Net tem DoS conhecido (GHSA-6527-9fp8-r4x6) e quebrava o restore com `NU1902`.

## 6.0.0

Versão com quebra de API, sem camada de compatibilidade com a 5.x. O guia de migração fica em `docs/migracao-6.0.md`.

### ⚠ Mudanças de comportamento (compilam, mas fazem outra coisa)

A lista completa está em `docs/migracao-6.0.md`, seção "Mudanças de comportamento". As que mais pegam:

- ⚠ Sessão compartilhada (pool) por padrão; a 5.x fazia login e logout por operação (`PerOperation`).
- ⚠ Update de chave inexistente lança `SankhyaNotFoundException` em vez de criar o registro (`VerifyExistenceOnUpdate`).
- ⚠ `UpdateAsync(entidade)` sem `Track` nem `NullableState<T>` lança `InvalidOperationException`.
- ⚠ `ReportParameter(nome, classe, valor)`: a ordem mudou em relação ao `Parametro(classe, nome, valor)` e a antiga compila.
- ⚠ Timeout de 100 s por tentativa (era 1 dia) e repetição de leituras em falha transitória.
- ⚠ `BaseUrl` sem `/mge` ou com `http` (sem `AllowHttp`) derruba a aplicação na subida.
- ⚠ A mensagem de erro não tem mais o prefixo `SNK Error:`; trate por `Kind`.
- ⚠ Conversões de data e número independentes da cultura da máquina; inteiros do dicionário do SQL voltam como `long`.
- ⚠ JSON sem camelCase por padrão (`JsonSerialize()` saiu).

### Núcleo (P1)

- **Transporte próprio, sem Refit** (#30, #18). `HttpClient` pelo `IHttpClientFactory`, sem `CookieContainer`: a sessão só vai no header que o pacote monta (#8). Timeout por chamada (padrão de 100 s) e https obrigatório, salvo `AllowHttp` para desenvolvimento. Envelopes XML com LINQ to XML/`XmlWriter` em UTF-8 e JSON com `Utf8JsonWriter`/`JsonDocument`, sem `XmlSerializer` nem serialização por reflexão.
- **`SankhyaClient`** (`SankhyaClient.Create(options)` ou `services.AddSankhya(...)`) com `Session`, `Repository<T>(entidade)`, `Sql`, `Reports` e `Transport` (#7).
- **Opções validadas na inicialização** (`SankhyaClientOptions`, `ValidateOnStart`): URL absoluta terminada em `/mge`, https, usuário e senha.
- **Sessão** (#9). O padrão é `Shared`, um pool de até `MaxSessions` sessões reaproveitadas, uma operação por vez em cada, porque o Sankhya recusa requisições simultâneas na mesma sessão. Sessão expirada (`status="3"`) é renovada e a operação repetida uma vez. Logout no `DisposeAsync`. `PerOperation` mantém o comportamento da 5.x. `Session.LoginAsync/LogoutAsync` servem para sessão explícita.
- **`CancellationToken`** em todos os métodos públicos (#10).
- **Relatórios** (#11). `Reports.GenerateAsync(codigo, parametros)` gera e baixa o arquivo na mesma sessão e devolve `SankhyaReportFile` com conteúdo, `ContentType`, formato e permissões.
- **Resiliência** (#32): nova tentativa só em falha transitória de transporte e só em operações idempotentes (login, loadRecords, executeQuery). Escritas nunca se repetem por falha de transporte.
- **Observabilidade** (#31): logs estruturados (`LoggerMessage`), `ActivitySource` e `Meter` `SankhyaAPI.Client`, sem valores de campo, parâmetro ou SQL.
- **Target frameworks** `net8.0` e `net10.0`. Saem as dependências Refit, Refit.Xml, Refit.HttpClientFactory, Azure.Core e Swashbuckle.
- `SankhyaTruncatedResultException` para o corte de 5000 linhas do executeQuery.

### Mapa e modelo (P2)

- **Mapa fluente por modelo** (#24): `SankhyaEntityMap<T>` com `Entity`, `Key(...).AutoNumbered()`, `Property(...)` (com `.Options(...)` e `.ReadOnly()`), `Computed(...)` (um campo do domínio em várias colunas, com `.Writes(coluna, SankhyaType)` e leitura composta explícita por `.Reads(...)`), `Joined(...)` (campo de entidade ligada, `<entity path>`) e `Presentation(...)` (campos de apresentação). O domínio fica sem atributos nem tipos do pacote. Registre com `SankhyaMaps.Register<TMap>()` ou `AddEntity<T, TMap>()`.
- **Conversores nomeados** `SankhyaType` (Text, Integer, Decimal, Date, DateTime, Time em HHMM, YesNo, Options) e `ISankhyaConverter<T>` para tipos próprios. Nenhuma conversão depende da cultura da máquina.
- **Atributos como alternativa**: `[SankhyaEntity]`, `[Key]`, `[XmlElement]` e `[SankhyaPresentation]` produzem o mesmo mapa (paridade de envelope testada byte a byte).
- **Chave composta** com no máximo um campo auto-numerado, validada na montagem do mapa (#26). No insert, a chave gerada é preenchida no próprio objeto.
- **Update parcial em três modos** (#25): campos explícitos (`UpdateAsync(e, u => u.Set(x => x.A).Clear(x => x.B))`), rastreamento por cópia (`Track(e)` + `UpdateAsync(e)`) e `NullableState<T>` no modelo. `UpdateAllAsync` manda tudo, só quando pedido.
- **`NullableState<T>` imutável** (#16): `readonly struct` com `Set(v)`, `Clear()`, `Unset`; JSON pelo valor puro.
- `Repository<T>()` resolve o nome da entidade pelo mapa ou por `[SankhyaEntity]`. `SankhyaModelBase` deixa de existir.

### Consultas (P3)

- **Consulta fluente** `repo.Query()`: `Where(expressão, valores...)` com tipo inferido e contagem de `?` conferida, `OrderBy`/`OrderByDescending` pela coluna mapeada, `ToListAsync`, `ToPageAsync`, `FirstOrDefaultAsync` e **`StreamAsync`** (`IAsyncEnumerable` paginado, sem carregar tudo em memória) (#27).
- **`GetAsync([chave...])`** pela chave simples ou composta.
- **Atributos do loadRecords** (#28): `ModifiedSince` (exige `LOGTABOPER` no Sankhya; sem ele, `CORE_E07537`), `IgnoreCalculatedFields`, `FileBasedPagination`. As entidades ligadas já estão no mapa (`Joined`). Comportamento sondado na homologação e registrado em `docs/sankhya-protocolo.md`.
- **SQL cru seguro** (#29): `ISankhyaSql` recebe `SankhyaSql`, uma string interpolada que escapa e formata cada valor pelo tipo (dialeto SQL Server ou Oracle em `SankhyaClientOptions.Dialect`). `SankhyaSql.Raw` serve para trechos fixos.
- **`QueryPagedAsync`** percorre resultados de qualquer tamanho com `OFFSET ... FETCH` e recusa SQL com `ORDER BY` próprio. **`QueryTopAsync`** limita com `maxRows` e avisa se há mais linhas (pede uma a mais, porque o servidor não marca `burstLimit` com `maxRows`).
- Números inteiros do executeQuery voltam como `long` no dicionário (antes, `decimal`).

### Pacotes, testes e documentação (P5)

- **`SankhyaAPI.Client.Testing`** (#33): servidor fake do `service.sbr` (WireMock.Net), `CreateClient()` e `SankhyaMapAssert.RoundTrip`, publicado junto pelo workflow.
- **Benchmark** do mapeamento (#35) em `benchmarks/`.
- **Metadados do pacote** (#19): descrição, documentação XML, símbolos (`snupkg`), SourceLink, build determinístico no CI e licença sem aceite obrigatório.
- **Superfície pública reduzida** (#34): envelopes, cliente Refit, helpers de reflexão, `SankhyaModelBase`, `XmlSerialable`, `IProxysable` e `SankhyaObjectKey` saíram. Chamadas livres ficam em `ISankhyaTransport`.
- README reescrito, guia de migração em `docs/migracao-6.0.md` e referência do protocolo em `docs/sankhya-protocolo.md`.

### Erros tipados

- **`SankhyaErrorKind`** em toda exceção: AuthenticationFailed, SessionExpired, Concurrency, InvalidRequest, QueryFailed, InvalidValue, DuplicateKey, ConstraintViolation, BusinessRule, NotFound, ResultTruncated, NotConfigured, Timeout, Unavailable, Unknown. Cada categoria tem `SuggestedHttpStatus` (401, 409, 400, 422, 404, 501, 504, 503, 502), e nunca 500 para erro conhecido. `Field` traz o campo quando a mensagem do servidor o identifica, e `ToProblem()` gera um `ProblemDetails` (RFC 9457).
- **Classificação pelas respostas reais da homologação**: `tsErrorCode` quando há e, para erros do banco (mensagem crua do SQL Server ou do Oracle), o padrão do texto. Toda recusa de gravação sem erro técnico reconhecido (trigger, evento, validação) vira **`SankhyaBusinessRuleException`**, com a mensagem da regra limpa (sem "SNK Error:", sem a frase de rollback da trigger, sem código e pilha do Oracle).
- Subclasses para `catch`: `SankhyaAuthenticationException`, `SankhyaSessionExpiredException`, `SankhyaBusinessRuleException`, `SankhyaNotFoundException`, `SankhyaTruncatedResultException`, `SankhyaTransportException` (timeout e indisponível; antes era `HttpRequestException`).
- **Update de chave inexistente não cria mais registro**: o saveRecord do Sankhya é um upsert. `VerifyExistenceOnUpdate` (padrão ligado) confere as chaves antes e lança `SankhyaNotFoundException`.
- Validado em tabelas reais com dezenas de triggers (TGFCAB, TGFITE, TGFCTT): RAISERROR de trigger vira `BusinessRule` sem o prefixo `SQL-5xxxx`, `CORE_E00912`/`CORE_E00916` e "Data truncation" viram `InvalidValue`, "X não existe: PK[...]" vira `NotFound` no removeRecord e `InvalidValue` no saveRecord (registro referenciado), a regra do item de nota (TGFITE) vira `BusinessRule`, e gravação recusada **sem mensagem** (como incluir item de nota pelo CRUD genérico) vira `Unknown` com explicação, nunca `BusinessRule`.
- `UpdateFields.Set/Clear` e `OrderBy` aceitam lambda convertida para `object` (`x => (object)x.Campo`).
- Correções vindas da revisão: timeout no download do relatório, sessão devolvida ao pool depois do dispose agora é encerrada, descarte síncrono da sessão (DI), `ORDER BY` reconhecido só como palavra, `?` dentro de literal não conta como parâmetro, `QueryTopAsync` até 4999 linhas (sem falso positivo de `HasMore`).

### Source generator e AOT (P4)

- **Source generator** empacotado no próprio NuGet (`analyzers/dotnet/cs`). Para cada modelo usado num `SankhyaEntityMap<T>` ou marcado com `[SankhyaEntity]`, gera acessores diretos e se registra por `[ModuleInitializer]`. Com isso, o pacote não usa reflexão nem compila expressões em tempo de execução (#17).
- **Diagnósticos de compilação**: SNK001 (mais de um auto-numerado na chave), SNK002 (coluna repetida), SNK003 (tipo sem conversão), SNK004 (campo calculado sem `Reads`), SNK005 (SQL montado por concatenação), SNK006 (`null` atribuído a `NullableState`), SNK010 (modelo inacessível ao código gerado, sem AOT).
- **`IsAotCompatible`** com zero avisos de trimming e AOT. `samples/AotSmoke` publica com NativeAOT e avisos como erro.
- Correção: coluna vazia numa propriedade de tipo de valor não anulável deixa o valor padrão, em vez de falhar.

## 5.2.0

Correções da auditoria (entrega A de `docs/plano-correcao.md`). Nenhuma assinatura pública mudou, mas há mudanças de comportamento, marcadas com ⚠.

### Novo

- `FindAsync(expression, parameters, orderBy)`: filtro com `?` e valores enviados como `<parameter>`, fora da expressão. Fábricas `Parameter.Texto/Inteiro/Decimal/Data/DataHora` (#2).
- `FindPageAsync(expression, parameters, page, orderBy)`, que devolve `SankhyaPage<T>` (`Items`, `Page`, `HasMoreResult`), com 50 registros por página (#2).
- `IBaseService<T>` expõe os dois métodos acima, com corpo padrão para não quebrar implementações próprias da interface.
- `SankhyaException` (`Status`, `ServiceName`, `TsErrorCode`) e `SankhyaSessionExpiredException` (`status="3"`), no namespace `SankhyaAPI.Client.Exceptions` (#5).

### Corrigido

- O logout de fato encerra a sessão. Antes ele chamava `/mge/mge/service.sbr` com um cookie sem `JSESSIONID=` e a sessão continuava aberta no servidor (#1).
- `QueryRawAsync` e `QueryAsDictionaryAsync` usam o `order` de cada coluna e não trocam mais colunas quando o `fieldsMetadata` vem fora de ordem. Coluna repetida lança `InvalidOperationException` com o nome dela (#3).
- `TsError.StatusMessage` traz a mensagem decodificada em vez de `System.Byte[]` (#4).
- A leitura de `<entities>` mapeia cada coluna pelo nome (pela `<metadata>` da resposta ou pelos campos pedidos). Um campo omitido ou fora de ordem não desalinha mais os seguintes, e a leitura para em `</entities>` (#6).
- Um `idusu` vazio ou inválido no login não lança mais `FormatException` (#14).
- O XML enviado declara `charset=UTF-8`, que é a codificação real do corpo. Antes, loadRecords e removeRecord declaravam ISO-8859-1. A homologação lê o corpo como UTF-8 nos dois casos, então não havia corrupção ali (#15).
- ⚠ `QueryRawAsync` e `QueryAsDictionaryAsync` lançam `SankhyaException` quando o servidor corta o resultado no limite de 5000 linhas do executeQuery (`burstLimit`). Antes, as 5000 linhas eram devolvidas como se fossem o resultado inteiro. Para mais linhas, pagine com `ORDER BY ... OFFSET ... FETCH NEXT ...` ou use `FindPageAsync`. O loadRecords (`FindAsync`) não tem esse limite.
- O executeQuery pede `outputType=json`. Antes, com SQL inválido, o servidor respondia em XML e a mensagem do erro se perdia num `HttpRequestException`.
- Reflexão em cache por tipo (`ModelMap`), sem `dynamic` e sem busca linear por campo a cada linha (primeira parte do #17).

### ⚠ Mudanças de comportamento

- **O erro é decidido pelo `status` da resposta** (#5). Uma resposta com `status` diferente de `1` lança exceção mesmo sem mensagem. Uma resposta com `status="1"` e mensagem não lança mais. As exceções passaram de `Exception` para `SankhyaException`: `catch (Exception)` continua funcionando, mas um teste com `Assert.ThrowsAsync<Exception>` (tipo exato) precisa ser trocado.
- **Insert exige as chaves sem auto numeração** (#13). Uma chave `[Key("X")]` sem `autoEnumerable` precisa estar preenchida (`Set`) no `CreateAsync`/`CreateManyAsync`, como o README já dizia. Antes o insert ia para o servidor sem ela.
- **Mensagens de erro de conversão sem o valor do campo** (#12). A conversão lança `FormatException` com o nome e o tipo da propriedade. O valor fica só em `exception.Data["Valor"]` (pode ser dado pessoal e mensagens vão para log).
- **O envelope só pede campos mapeados.** Propriedades sem `[XmlElement]`/`[Key]` não geram mais `<field />` sem nome no loadRecords/saveRecord.
