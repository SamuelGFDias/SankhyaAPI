# Protocolo do Sankhya: referência constatada

O que o servidor do Sankhya (`service.sbr`) faz de fato, constatado contra a homologação entre 2026-11-07 e 2026-11-08 (tamanho de página em 2026-12-31, noutra homologação) e conferido com a documentação oficial onde ela existe. **Consulte este arquivo antes de pesquisar na web.** Quando algo novo for descoberto, acrescente aqui com a data e como foi verificado.

Legenda da coluna "Fonte":
- **H**: sondado na homologação com `scripts/sondar-sankhya.sh` ou por teste real;
- **T**: coberto por teste real em `tests/SankhyaAPI.Client.Tests/Real/`;
- **D**: documentação oficial, não sondado.

Ambiente sondado: Sankhya com SQL Server 2022. A URL e as credenciais ficam em `~/.config/sankhyaapi/teste.env` (permissão 600) e nunca entram no repositório.

## 1. Documentação oficial

- Índice da documentação (bom ponto de partida): https://developer.sankhya.com.br/llms.txt
- loadRecords: https://developer.sankhya.com.br/reference/get_loadrecords
- Critérios do loadRecords: https://developer.sankhya.com.br/reference/get_criteriosloadrecords
- loadView (sem paginação): https://developer.sankhya.com.br/reference/get_loadview
- **Não existe página do `DbExplorerSP.executeQuery`.** Tudo o que está na seção 5 foi sondado.
- Páginas que dão 404 (não insistir): `/reference/como-fazer-consulta-de-dados` e `/reference/executequery`.

## 2. Chamada, sessão e status

| Fato | Fonte |
|---|---|
| A URL base termina em `/mge`. Os serviços ficam em `{base}/service.sbr?serviceName=<Servico>` | H/T |
| Para receber JSON, acrescente `&outputType=json` na URL. **Sem isso, o executeQuery com erro responde em XML**, mesmo com o pedido em JSON | H/T |
| **Login:** `MobileLoginSP.login` com XML `<serviceRequest serviceName="MobileLoginSP.login"><requestBody><NOMUSU>u</NOMUSU><INTERNO>senha</INTERNO></requestBody></serviceRequest>`. A resposta traz `<jsessionid>` e `<idusu>` (este em base64 sobre ISO-8859-1) | H/T |
| A sessão vai no header `Cookie: JSESSIONID=<jsessionid>`, sem sufixo `.master` | H/T |
| **Logout:** `MobileLoginSP.logout` na mesma rota (`{base}/service.sbr`), com o mesmo cookie. Responde `status="1"` e encerra a sessão de fato | H/T |
| Um logout em rota errada (`/mge/mge/...`) ou com cookie sem `JSESSIONID=` responde HTTP 200 e **não** encerra a sessão: falha silenciosa | H |
| Atributo `status`: `1` = sucesso, `0` = erro, `3` = não autorizado (sessão expirada, encerrada ou inventada). Vale para XML e JSON | H/T |
| `status="2"` = sucesso com mensagem: um botão de ação Java que chama `setMensagemRetorno` responde 2 com o texto em `statusMessage`. O pacote trata 2 como sucesso desde a 6.3.0 | H (2026-12-01, via sankhya-ai) |
| **Serviços de outros módulos** ficam em `{raiz}/<modulo>/service.sbr`, ao lado do `/mge`, com a sessão do `/mge` no parâmetro `mgeSession=<jsessionid>` (as telas fazem assim). `CACSP` (Central de Notas) e `SelecaoDocumentoSP` (faturamento) só existem no `mgecom`; no `/mge` respondem "Nenhum provedor foi encontrado". O Flow fica no `workflow`. `LiberacaoLimitesSP` e `BaixaFinanceiroSP` ficam no `/mge`. O pacote aceita `modulo@Servico` no transporte | H (2026-12-11) |
| Com `status="3"`, a mensagem é "Não autorizado." | H |
| **Uma escrita com sessão morta não executa:** saveRecord e removeRecord voltam `status="3"` sem gravar nem apagar. Por isso, repetir depois de renovar a sessão é seguro | H |
| `status="1"` pode vir acompanhado de `statusMessage` (aviso), e isso não é erro | H |
| No XML, `statusMessage` vem em base64 sobre ISO-8859-1, às vezes dentro de `<![CDATA[...]]>` e com quebra de linha no fim. No JSON, vem em texto puro | H/T |
| `<tsError tsErrorCode="..." tsErrorLevel="...">` traz um `<statusMessage>` também em base64 | T (fake) |
| Uma requisição concorrente com sessões diferentes na mesma instância não se mistura (12 chamadas simultâneas) | T |
| **A mesma requisição repetida na mesma sessão, enquanto a primeira roda, é recusada** com `status="4"`: "O serviço foi cancelado por situação de concorrência. Essa mesma sessão HTTP fez a requisição duas vezes simultaneamente." Em 2026-11-20 se constatou que a recusa vale para requisição **idêntica** (mesmo serviço e mesmo corpo). Duas consultas diferentes na mesma sessão rodaram em paralelo, sem recusa, e uma consulta leve passou com uma pesada em andamento. O pacote mantém o pool com uma operação por vez em cada sessão (`MaxSessions`) por segurança, e a repetição automática é justamente o caso recusado | H |
| **O servidor não interrompe a requisição quando o cliente desiste.** Uma consulta de ~16 s abandonada pelo cliente aos 3 s seguiu rodando até o fim: a mesma consulta reenviada na sessão foi recusada por concorrência até ~16 s e aceita depois. Um `removeRecord` de contato que estourou os 100 s do cliente excluiu o registro (teste real, 2026-11-20). Timeout do cliente **não** é cancelamento: uma escrita que estourou o tempo pode ter sido gravada | H/T |

## 3. Encoding

| Fato | Fonte |
|---|---|
| O servidor lê o corpo XML **como UTF-8, qualquer que seja o charset declarado** (ISO-8859-1, UTF-8 ou nenhum, no header ou na declaração XML). Teste usado: `LEN(?) = 1` com `'Ã'` em UTF-8 | H |
| As respostas variam no charset declarado: o loadRecords declara UTF-8 e o logout e os erros, ISO-8859-1. Leia o charset de cada resposta, sem supor um único | H |
| Texto acentuado gravado pelo saveRecord chega intacto no banco (conferido por `UNICODE(SUBSTRING(...))` via executeQuery) | T |

## 4. loadRecords (`CRUDServiceProvider.loadRecords`)

Envelope XML:

```xml
<serviceRequest serviceName="CRUDServiceProvider.loadRecords"><requestBody>
  <dataSet rootEntity="Usuario" includePresentationFields="S" parallelLoader="false"
           disableRowsLimit="false" offsetPage="0" orderByExpression="this.CODUSU DESC">
    <entity path=""><field name="CODUSU"/><field name="NOMEUSU"/></entity>
    <criteria><expression>this.NOMEUSU LIKE ? AND this.CODUSU &gt; ?</expression>
      <parameter type="S">JO%</parameter><parameter type="I">0</parameter></criteria>
  </dataSet></requestBody></serviceRequest>
```

| Fato | Fonte |
|---|---|
| A resposta traz `<entities total="N">`, com `<metadata><fields><field name="..."/>` e `<entity><f0>...</f0><f1>...</f1></entity>`. `fN` é o índice na `<metadata>` | H |
| Com `includePresentationFields="S"`, campos de apresentação são **acrescentados no fim** (por exemplo `GrupoUsuario_NOMEGRUPO`). Mapeie as colunas pelo nome da `<metadata>`, nunca pela posição dos campos pedidos | H |
| `disableRowsLimit="true"` traz **tudo, sem limite**: 47.269 linhas em `Campo` (TDDCAM) e 10.077 em `Cidade` (TSICID). Cuidado com memória | H/T |
| Paginação: `disableRowsLimit="false"` + `offsetPage="N"` (começa em 0) traz **50 por página**. A resposta traz `hasMoreResult="true"`, `offsetPage` e `offset` (= N×50). O 50 é fixo: ver 4.1 | H/T/D |
| Sem `offsetPage` e com `disableRowsLimit="false"`: corta em **500** e marca `limitedResultSize="500"` em `<entities>` (sem `hasMoreResult`). Exatamente 500 registros também vêm marcados | H/T |
| A paginação passa do registro 5000 (página 100 ou mais) sem problema | H/T |
| Uma página depois do fim vem vazia, com `hasMoreResult` falso | T |
| `orderByExpression` ordena, separado do `<criteria>`. Aceita `DESC`. Não está documentado oficialmente | T |
| Parâmetros: um `?` na expressão para cada `<parameter type="X">`, em ordem. Tipos: `S` texto, `I` inteiro, `F` decimal com ponto, `D` data `dd/MM/yyyy`, `H` data e hora `dd/MM/yyyy HH:mm:ss` | T/D |
| **O parâmetro é valor, não SQL.** `' OR '1'='1`, `'; DELETE ...; --` e marcação XML viram texto e não afetam a consulta | T |
| Um parâmetro `I` com texto não numérico (`1 OR 1=1`) é recusado pelo servidor | T |
| Os valores das datas voltam como `dd/MM/yyyy HH:mm:ss`, os decimais com ponto, a hora (`T`) como número HHMM e a opção como o código | T |
| Sem registros: `<entities total="0">`, só com `<metadata>` | H |
| `useFileBasedPagination="true"`: **aceito e ignorado**. A resposta é byte a byte idêntica (Cidade, páginas 0, 1 e 150) e a página continua de 50. A página depois do fim (215) volta `total="0" hasMoreResult="false" offset="10750"`. `total` é o tamanho da página, não da tabela | H/T |
| `modifiedSince="2026-01-01T00:00:00"`: **erro** `status="0"`, `tsErrorCode="CORE_E07537"`, "Necessario habilitar o parametro 'LOGTABOPER'.", em qualquer data e entidade. Exige o parâmetro `LOGTABOPER` habilitado no Sankhya (não habilitado na homologação) | H/T |
| `ignoreCalculatedFields="true"`: sem mudança pedindo campos normais. O efeito sobre campos calculados não foi constatado | H/T |
| **Entidades ligadas:** `<entity path="UnidadeFederativa"><field name="UF"/></entity>` junto com `<entity path="">`. A coluna vem na `<metadata>` como `UnidadeFederativa_UF`, depois dos campos de `path=""`. O caminho é o nome da instância ligada (`TDDLIG`, `TIPLIGACAO='I'`; as de Cidade são Parceiro, UnidadeFederativa, Regiao, AliquotaISS...). `tryJoinedFields="true"` não muda nada. Caminho inexistente dá `CORE_E03405` ("Relacionamento: 'Foo' não encontrado em: 'Cidade'"); campo inexistente ou com ponto (`UnidadeFederativa.UF` em `path=""`) dá `CORE_E04064` ("Descritor do campo ... inválido"). Valores podem vir com espaços à direita | H |

### 4.1 Tamanho de página e leitura de volume

Sondado em 2026-12-31, só com leitura.

| Fato | Fonte |
|---|---|
| **Nenhum atributo de tamanho de página foi encontrado.** 361 nomes (`pageSize`, `rowsPerPage`, `limit`, `maxRows`, `tamanhoPagina`...) com valor 51 são ignorados sem erro, como atributo do `dataSet`, elemento, parâmetro da URL e em JSON; a página continua de 50. São tentativas: não provam que não exista outro nome | H |
| **Continuação pela chave:** `disableRowsLimit="false"` sem `offsetPage`, ordenado pela chave, com `this.CHAVE > ?` no critério, até a resposta vir sem `limitedResultSize`. 10.081 cidades em 21 chamadas, sem repetir nem pular, também com duas leituras simultâneas e com chave composta. É o que o `StreamAsync` faz | H/T |
| `parallelLoader="true"` muda a página: a primeira resposta traz 150 registros e um `pagerID`; as seguintes, pedidas com `pagerID` e `pageNumber`, sem `offsetPage`, trazem 300, até vir uma sem `pagerID`. 51.480 linhas de `Campo` em 173 chamadas | H |
| Com `parallelLoader="true"`, `hasMoreResult` vem `false` mesmo havendo mais, e `offsetPage` é ignorado (repete os mesmos 150). `pagerID` junto com `offsetPage` não respondeu em 12 s | H |

**Por que o pacote não usa `parallelLoader="true"`** (H):

- **Duas leituras ao mesmo tempo travam:** a que começou antes para de responder até o timeout do cliente, mesmo em sessões e entidades diferentes. Só foi testado com um usuário.
- **O `pageNumber` é ignorado:** cada chamada consome o próximo bloco. Repetir uma chamada que falhou pula registros sem aviso.
- **O `pagerID` expira:** depois de 5,5 minutos parado, a chamada falha com "Erro interno (NPE)".

## 5. executeQuery (`DbExplorerSP.executeQuery`)

Envelope JSON: `{"serviceName":"DbExplorerSP.executeQuery","requestBody":{"sql":"SELECT ..."}}`, sempre com `&outputType=json` na URL.

| Fato | Fonte |
|---|---|
| Resposta: `responseBody.fieldsMetadata` (`name`, `description`, `order` a partir de 1, `userType` I/S/...), `rows` (lista de listas), `burstLimit`, `timeQuery` e `timeResultSet` | H |
| **A posição da coluna é `order - 1`**, não a ordem em que o `fieldsMetadata` chega | T (fake) |
| **Teto fixo de 5000 linhas.** Acima disso o resultado é cortado em 5000 e vem `burstLimit: true`. Não há como aumentar | H/T |
| `maxRows` no `requestBody` **só reduz** o limite (`"maxRows":"10"` traz 10 linhas). Acima de 5000, continua cortando em 5000. **Com `maxRows`, o `burstLimit` vem falso mesmo havendo mais linhas**: para detectar, peça `n + 1` | H |
| Não há campo de ordenação, paginação ou parâmetros. `orderBy`, `orderByExpression`, `offset`, `offsetPage`, `page`, `pageSize`, `limit`, `rowsLimit` e `disableRowsLimit` são ignorados | H |
| Paginar só dentro do SQL: `... ORDER BY X OFFSET n ROWS FETCH NEXT m ROWS ONLY` funciona (SQL Server) | H/T |
| O SQL Server **recusa `ORDER BY` dentro de subconsulta** (tabela derivada) sem `TOP`/`OFFSET`. Embrulhar o SQL do usuário em `SELECT * FROM (...) q ORDER BY ... OFFSET` só funciona se o interno não tiver `ORDER BY` | H |
| SQL inválido: `status="0"` e `statusMessage` em texto puro, com a mensagem do banco | T |
| Os valores de `rows` vêm como tipos JSON. Com o `ObjectToInferredTypesConverter` do Refit, viram `long`, `string` e assim por diante, não `JsonElement` | T (fake) |
| O SQL roda com o poder do usuário de integração: concatenar entrada do usuário é injeção | — |
| O `requestBody` JSON aceita escape Unicode (`\u0027` para `'`): o `Utf8JsonWriter` padrão escapa aspas e o servidor lê corretamente | T |
| Data no SQL Server: `CONVERT(DATETIME, '2026-11-07T14:30:00', 126)` e `CONVERT(DATE, '2026-11-07', 23)` funcionam no executeQuery | T |

## 6. saveRecord e removeRecord

| Fato | Fonte |
|---|---|
| **Insert** (`CRUDServiceProvider.saveRecord`): `<dataSet rootEntity="X"><entity path=""><field name=.../></entity><dataRow><localFields><CAMPO>v</CAMPO></localFields></dataRow></dataSet>`. Os campos de chave auto-numerada são omitidos | H/T |
| **Update:** o mesmo envelope, com `<dataRow><localFields>...</localFields><key><CHAVE>v</CHAVE></key></dataRow>`. Campos ausentes ficam como estão. Um elemento vazio (`<CAMPO />`) apaga o valor | T |
| A resposta do saveRecord devolve as entidades gravadas (`<entities>`), inclusive a chave gerada | T |
| **Vários `<dataRow>` numa chamada só funciona:** 120 registros num único saveRecord | T |
| **Delete** (`CRUDServiceProvider.removeRecord`): `<requestBody><entity rootEntity="X"><id><CHAVE>v</CHAVE></id>...</entity></requestBody>`, com um `<id>` por registro e as várias partes da chave composta dentro dele | H/T |
| Chave composta com um campo auto-numerado (por exemplo NUNOTA + SEQUENCIA): no insert vai só a parte não numerada; no update e no delete, as duas | T (fake); falta real |

## 6.1 Erros (sondados em 2026-11-08)

Regra geral: **o Sankhya responde HTTP 200 em quase tudo**, inclusive login inválido e rota inexistente. O tipo do erro só aparece no `status`, no `tsErrorCode` (quando há) e no texto. Os erros do banco chegam com a mensagem crua do SQL Server, sem código. O pacote classifica cada erro em `SankhyaErrorKind`, com um status HTTP sugerido (`SankhyaErrorClassifier`).

| Cenário | Serviço | status | tsErrorCode | Mensagem (decodificada) | Categoria / HTTP |
|---|---|---|---|---|---|
| Senha errada | login | 0 | CORE_E01434 | Usuário/Senha inválido. | AuthenticationFailed / 401 |
| Usuário inexistente | login | 0 | CORE_E01428 | Usuário/Senha inválido. | AuthenticationFailed / 401 |
| Sessão expirada | qualquer | 3 | — | Não autorizado. | SessionExpired / 401 (renovada e repetida uma vez) |
| A mesma requisição repetida na mesma sessão enquanto a primeira roda | qualquer | 4 (0 em registro anterior) | — | O serviço foi cancelado por situação de concorrência... | Concurrency / 409 (a sessão é descartada do pool) |
| Entidade inexistente | loadRecords | 0 | — | Não foi encontrado objeto de acesso a dados para este BMP: mge-dwf:X | InvalidRequest / 400 |
| Campo inexistente | loadRecords | 0 | CORE_E04064 | Descritor do campo 'X' inválido. | InvalidRequest / 400 (Field) |
| Expressão inválida | loadRecords | 0 | — | Sintaxe incorreta próxima a '='. | InvalidRequest / 400 |
| Coluna inexistente na expressão | loadRecords | 0 | — | O identificador de várias partes "Usuario.X" não pôde ser associado. | InvalidRequest / 400 |
| Parâmetro `I` com texto | loadRecords | 0 | CORE_E02271 | Erro de conversão para número: abc | InvalidValue / 422 |
| Faltando parâmetro | loadRecords | 0 | — | Parametros informados insuficientes para o critério de consulta. | InvalidRequest / 400 |
| modifiedSince sem LOGTABOPER | loadRecords | 0 | CORE_E07537 | Necessario habilitar o parametro 'LOGTABOPER'. | NotConfigured / 501 |
| Chave duplicada | saveRecord | 0 | — | Violação da restrição PRIMARY KEY 'PK_AD_TESTE'. Não é possível inserir a chave duplicada... | DuplicateKey / 409 |
| Texto maior que a coluna | saveRecord | 0 | — | Propriedade 'AD_TESTE.TEXTO' com largura acima do limite: (150 > 100) | InvalidValue / 422 (Field) |
| Inteiro com texto | saveRecord | 0 | — | Erro de conversão de valor para o campo 'INTEIRO': abc | InvalidValue / 422 (Field) |
| Campo inexistente | saveRecord | 0 | — | Campo não existe: AD_TESTE->X | InvalidRequest / 400 (Field) |
| SQL com erro de sintaxe | executeQuery | 0 | — | O comando SELECT está em formato inválido. | InvalidRequest / 400 |
| Tabela ou coluna inexistente | executeQuery | 0 | — | Nome de objeto 'X' inválido. / Nome de coluna 'X' inválido. | InvalidRequest / 400 |
| UPDATE/DELETE/INSERT/DDL | executeQuery | 0 | — | Permitido apenas a execução de consultas, a instrução possui 'UPDATE', 'DELETE' ou 'INSERT'... DDL que não começa por SELECT: "O comando SELECT está em formato inválido." | InvalidRequest / 400 |
| Divisão por zero | executeQuery | 0 | — | Erro de divisão por zero. | QueryFailed / 400 |
| RAISERROR na consulta | executeQuery | 0 | — | o texto do RAISERROR, cru | QueryFailed / 400 |

**Aceito sem erro, mas atenção:**

| Cenário | Comportamento constatado | Como o pacote trata |
|---|---|---|
| **Update de chave inexistente** | **cria o registro** (upsert), `status="1"` | `VerifyExistenceOnUpdate` (padrão ligado) consulta as chaves antes e lança `SankhyaNotFoundException` (404) |
| Delete de chave inexistente | `status="1"`, nada acontece | não detectável sem consulta extra |
| Insert sem a chave numa tabela de chave simples | o servidor **numera sozinho** (gerou ID 1, 2), mesmo sem a coluna marcada auto-numerada | o pacote exige a chave não auto-numerada; marque `AutoNumbered` quando o Sankhya numera |
| Data inválida (31/02/2026) e opção fora da lista (`Z`) | `status="1"`, gravado | sem validação no servidor: valide no domínio |
| Rota inexistente (`/mge/naoexiste.sbr`) | HTTP 200 | — |

**Notas e contatos (TGFCAB, TGFITE, TGFCTT), sondados em 2026-11-08:**

| Cenário | Resposta | Categoria |
|---|---|---|
| Trigger com RAISERROR (TGFCAB, data de negociação de 1900) | `status="0"`, "SQL-50001 Ano inferior ao limite permitido, veja o parâmetro de Limite Inferior para Ano. Nota de Nro Único: N." | BusinessRule (o pacote tira o prefixo `SQL-5xxxx`) |
| Validação do Sankhya (contato sem endereço) | "O preenchimento do endereço do contato é obrigatório." | BusinessRule |
| Empresa inexistente | `CORE_E00912` "Empresa não encontrada" | InvalidValue |
| TOP inexistente | `CORE_E00916` "TOP não encontrada." | InvalidValue |
| Tipo de venda inexistente (CODTIPVENDA 99999) | "Data truncation" | InvalidValue |
| Parceiro inexistente | "A instrução INSERT conflitou com a restrição do FOREIGN KEY "FK_TGFCAB_TGFPAR2"... column 'CODPARC'." | ConstraintViolation (Field = CODPARC) |
| `NUMNOTA` ausente no cabeçalho | "Não é possível inserir o valor NULL na coluna 'NUMNOTA'..." (o servidor não preenche; mande 0 em pedido) | ConstraintViolation |
| TIPMOV inválido (`Z`) | aceito, `status="1"` | sem validação no servidor |
| **Incluir item (ItemNota) pelo CRUD genérico** | `status="0"` com `<statusMessage></statusMessage>` **vazio**. **Não é falta de campo**: falha igual com as 47 colunas preenchidas copiadas de um item real, com `SEQUENCIA` explícita e só com as obrigatórias do banco (`CODEMP`, `CODPROD`). O único retorno com texto é "Campo não existe: ItemNota->X" quando se manda coluna fora do dicionário (como `VLRDESCRAT`) | Unknown, com a explicação. Item de nota exige o serviço de nota (`CACSP.incluirAlterarItemNota`), que **não existe no `/mge`** ("Nenhum provedor foi encontrado para o serviço") e cujo módulo `/mgecom` responde 302 nesta homologação |
| **Trigger/regra do item (TGFITE)**, update com quantidade negativa | "Não é possível inserir quantidade ímpar para o produto: - 108R00961" | BusinessRule |
| Update de item com produto inexistente | "Produto não existe: PK[999999999]" | InvalidValue (registro **referenciado** não existe; no removeRecord a mesma forma é NotFound) |
| Update de item com local inexistente | "A instrução UPDATE conflitou com a restrição do FOREIGN KEY "FK_TGFITE_TGFLOC"... column 'CODLOCAL'." | ConstraintViolation (Field = CODLOCAL) |
| Excluir contato inexistente | `status="0"` "Contato não existe: PK[4,210]" (a AD_TESTE devolve `status="1"`; depende da entidade) | NotFound |
| Ler item de nota por chave composta (`NUNOTA`, `SEQUENCIA`) | funciona pelo loadRecords | — |
| Contato (`CODPARC` + `CODCONTATO`): insert sem `CODCONTATO` | o servidor numera e devolve a chave completa | chave composta com a parte auto-numerada verificada |

Uma exclusão chegou a levar mais de 100 s uma vez (e concluiu no servidor depois do timeout do cliente). Isso não se repetiu em outras execuções nem com duas sessões: foi lentidão intermitente da homologação. O timeout padrão de 100 s ficou.

**Trigger com regra de negócio:** não foi possível criar uma trigger na primeira homologação (o executeQuery recusa DDL que começa sem SELECT; ver a seção 10 sobre o lote `SELECT ...; DDL`), então o caminho do saveRecord com RAISERROR não foi sondado. O que se viu: o banco devolve a mensagem crua (chave duplicada, RAISERROR na consulta), sem código. O pacote trata assim:
- toda recusa de saveRecord ou removeRecord que não bate com um erro técnico conhecido vira `BusinessRule` (422), com a mensagem da regra limpa;
- no SQL Server, sai a frase "A transação foi encerrada no gatilho...";
- no Oracle, `ORA-20xxx` (RAISE_APPLICATION_ERROR) também vira `BusinessRule`, e saem o código e a pilha `ORA-06512`.

Para confirmar, crie numa base de teste uma trigger em AD_TESTE com RAISERROR e rode `ErrosRealTests`.

### Limite conhecido: inclusão de item de nota (TGFITE) pelo CRUD

O insert de `ItemNota` pelo `CRUDServiceProvider.saveRecord` responde `status="0"` com mensagem vazia, e a causa não foi resolvida. O que já se sabe, para quem retomar:

- **Não é falta de coluna do banco:** falha igual com as 47 colunas preenchidas copiadas de um item real, com `SEQUENCIA` explícita e só com as `NOT NULL` sem default do banco (`NUNOTA`, `SEQUENCIA`, `CODEMP`, `CODPROD`).
- **Pista não testada:** no dicionário, `CODTPA` tem `requerido = S` (TDDPCO), mas no banco aceita nulo e é FK para `TGFTPA.CODTPA`. O item usado de modelo tinha `CODTPA` nulo, então a cópia não o incluiu. Um campo obrigatório no dicionário e anulável no banco é candidato a causar a falha silenciosa.
- O serviço próprio de nota (`CACSP.incluirAlterarItemNota`) não existe no `/mge`; o `/mgecom` respondeu 302 nesta homologação quando chamado com o cookie. Com a sessão em `mgeSession` (seção 12), ele grava o item: é o caminho de `client.Notes` (6.3.0).
- Update e leitura de item pela chave composta funcionam, e as triggers do item disparam no update (ver a tabela acima).

O pacote não contorna esse caso. Ele lança `SankhyaException` com `Kind = Unknown` e uma mensagem explicando que a entidade pode exigir o serviço próprio.

### Como descobrir os campos obrigatórios de uma entidade

A obrigatoriedade do Sankhya fica no dicionário (`TDDPCO`, propriedade `requerido` ou `required` com valor `S`/`true`), não só no `NOT NULL` do banco. Compare os dois:

```sql
-- obrigatórios no dicionário
SELECT C.NOMECAMPO, P.NOME, P.VALOR
FROM TDDCAM C JOIN TDDPCO P ON P.NUCAMPO = C.NUCAMPO
WHERE C.NOMETAB = 'TGFITE' AND P.NOME IN ('requerido', 'required');

-- NOT NULL sem default no banco
SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS
WHERE TABLE_NAME = 'TGFITE' AND IS_NULLABLE = 'NO' AND COLUMN_DEFAULT IS NULL;
```

Um campo obrigatório no dicionário e anulável no banco (como `CODTPA` na TGFITE) não dá erro de banco: é o Sankhya que recusa, às vezes sem mensagem. Em tabelas grandes, evite agregação ou filtro sem índice (`GROUP BY`, `WHERE coluna IS NOT NULL` na TGFITE passam de minutos); amostre pela chave.

## 7. Dicionário de dados e tipos

| Fato | Fonte |
|---|---|
| `TDDINS`: `NOMETAB` → `NOMEINSTANCIA` (nome da entidade). Uma tabela tem várias instâncias (`TSICID` → `Cidade`, `CidadeDestino`, ...). Tabela `AD_` criada pela tela fica com instância de mesmo nome | H |
| `TDDCAM`: `NOMETAB`, `NOMECAMPO`, `TIPCAMPO`, `TIPOAPRESENTACAO` (`P` padrão, `O` lista de opções), `DESCRCAMPO`, `NUCAMPO`. `TAMANHO` vem nulo, então o tamanho real só aparece em `INFORMATION_SCHEMA.COLUMNS` | H |
| `TDDOPC`: opções das listas (`NUCAMPO`, `VALOR`, `OPCAO`) | H |
| `TDDPCO`: propriedades de cada campo (`NUCAMPO`, `NOME`, `VALOR`). `requerido` (S/N) marca o campo obrigatório no Sankhya; há também `readOnly`, `visivel`, `nullable` | H |
| `TDDLIG` + `TDDINS`: ligações entre instâncias (o caminho usado em `<entity path>`) | H |
| Tipos (`TIPCAMPO` → SQL Server → .NET): `S` → `varchar(n)` → `string`; `I` → `int` → `int`/`long`; `F` → **`float`** → `decimal`/`double`; `D` → `datetime` → `DateOnly`; `H` → `datetime` → `DateTime`; `T` → **`smallint` (HHMM)** → `TimeOnly`; lista de opções → `varchar(10)` + `TDDOPC` → `enum` com `[XmlEnum]` | H/T |
| Checkbox criado pela tela vira **lista de opções com S/N** (`TIPOAPRESENTACAO="O"`) | H |
| Os nomes de campo `DECIMAL` e `DATA` são recusados na criação (erro `CORE_E01912`, provavelmente palavra reservada); `DATAHORA`, `HORA`, `TEXTO` são aceitos | H |
| O `F` gravado como `float` faz `1234.56` voltar exato nos testes, mas é ponto flutuante: não use para valor monetário que exija precisão | T |

## 8. Dados da homologação usados nos testes

| Dado | Uso |
|---|---|
| `TSIUSU` / `Usuario`, `CODUSU = 0` (SUP) existe em toda base, com cerca de 719 usuários | testes de leitura |
| `TSICID` / `Cidade`: `COUNT(*)` = 10.078; o loadRecords traz 10.077 | testes de volume (só leitura) |
| `TDDCAM` / `Campo`: 47.269 linhas | sondagem de volume |
| `AD_TESTE` / `AD_TESTE`: `ID` (int, chave sem auto numeração), `TEXTO` varchar(100), `INTEIRO` int, `AD_DECIMAL` float, `AD_DATA` datetime, `DATAHORA` datetime, `HORA` smallint, `ATIVO` S/N, `SITUACAO` A/I/P. Criada só para testes de escrita, e os testes a deixam vazia | testes de escrita (`Category=RealEscrita`) |

## 9. Como sondar algo novo

```bash
./scripts/sondar-sankhya.sh sql "SELECT TOP 5 NOMECAMPO FROM TDDCAM"
./scripts/sondar-sankhya.sh xml CRUDServiceProvider.loadRecords < envelope.xml
./scripts/sondar-sankhya.sh morta-sql "SELECT 1"    # mesma chamada com uma sessão já encerrada
```

O script lê a URL e as credenciais do arquivo de credenciais, nunca as imprime e faz logout no fim. Escrita só na `AD_TESTE`.

## 10. Exclusão lenta e timeout (2026-11-20, segunda homologação, SQL Server 2022 CU26)

Investigação do sintoma "a exclusão estoura o timeout, mas o registro é excluído". Fonte H, com as sondas e medições abaixo.

| Constatação | Fonte |
|---|---|
| O Sankhya executa a requisição até o fim mesmo depois que o cliente desiste (seção 2). A transação do `removeRecord` é confirmada no servidor, e só a resposta se perde | H/T |
| `@@LOCK_TIMEOUT = -1` nas conexões do Sankhya: uma escrita que encontra lock de outra transação **espera indefinidamente**. O banco usa RCSI (`is_read_committed_snapshot_on = 1`), mas a conferência de FK de um DELETE usa lock compartilhado mesmo com RCSI | H |
| Excluir uma linha-pai obriga o SQL Server a conferir cada FK que a referencia. Sem índice na coluna da tabela filha, cada conferência varre a filha inteira | H |
| TGFCTT (contato): 16 FKs a referenciam. `AD_TADOSE (CODPARC, CODCONTATO)` tem 711 mil linhas e não tem índice que comece pelas colunas da FK; a conferência equivalente (`SELECT COUNT(*) ... WHERE CODPARC = 4 AND CODCONTATO = 999999`) levou 10 s. As consultas das duas triggers de DELETE (TGFCAB, TCSOSE, TGFCAB_EXC) levaram 0,2 a 0,3 s cada | H |
| O teste real do contato levou 6 s com o servidor livre e passou de 100 s com o banco disputado por outra varredura grande: o tempo da exclusão depende da carga e de locks, porque as conferências são varreduras | H/T |
| TGFPAR (parceiro): 392 FKs, 336 sem índice na filha, entre elas `AD_INTCONTADORES.CODPARC` (146 milhões de linhas; a varredura equivalente passou de 300 s) e várias colunas da TGFCAB (1,16 milhão). TGFPRO (produto): 378 FKs, 280 sem índice, entre elas `AD_INTCONTADORES.CODPROD` e `TGFSEU.CODSERV` (9,5 milhões; 28 s) | H |
| **O executeQuery só confere o começo do texto.** Um lote `SELECT 1; CREATE INDEX ...` chega ao SQL Server, e o login do banco do Sankhya é `db_owner`. É um caminho para DDL que o Sankhya não previu; trate SQL montado por concatenação como risco alto (o `SankhyaSql` escapa a interpolação) | H |

**Índices criados na homologação (2026-11-20, a pedido do dono do ambiente, pelo lote `SELECT 1; CREATE INDEX ... WITH (ONLINE = ON)`):**

| Índice | Resultado |
|---|---|
| `AD_TADOSE_FKCTT` em `AD_TADOSE (CODPARC, CODCONTATO)` | Criado em 3,5 s. A conferência equivalente da FK caiu de 10 s para 0,1 s, e o `removeRecord` de contato, de ~0,9 s para ~0,3 s com o servidor livre (3 medições de cada lado). Para desfazer: `DROP INDEX AD_TADOSE_FKCTT ON AD_TADOSE` |
| `AD_INTCONTADORES (CODPARC)` e `(CODPROD)` (146 milhões de linhas, 235 GB) | **Não criado.** O Sankhya corta o executeQuery aos 10 minutos ("The query has timed out") e o `CREATE INDEX` é desfeito. Índice em tabela desse porte precisa ser criado direto no banco pelo DBA (de preferência `ONLINE = ON, RESUMABLE = ON`) |

O executeQuery tem, portanto, um **timeout de servidor de 10 minutos** (diferente do `removeRecord`, que rodou além dos 100 s do cliente até o fim).

O pacote avisa sobre esses índices sozinho (6.1.0): `MissingIndexWarnings` e `client.Diagnostics.FindMissingForeignKeyIndexesAsync` (README, "Exclusão lenta e índices").

Consulta que lista as FKs sem índice na filha para uma tabela-pai (só catálogo, leve):

```sql
SELECT OBJECT_NAME(fk.parent_object_id) FILHA, c.name COLUNA,
       (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = fk.parent_object_id AND p.index_id IN (0,1)) LINHAS
FROM sys.foreign_keys fk
JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id AND fkc.constraint_column_id = 1
JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
WHERE fk.referenced_object_id = OBJECT_ID('TGFCTT')
  AND NOT EXISTS (SELECT 1 FROM sys.index_columns ic WHERE ic.object_id = fkc.parent_object_id
                  AND ic.column_id = fkc.parent_column_id AND ic.key_ordinal = 1)
ORDER BY LINHAS DESC
```

## 11. Componentes de BI e dashboards (homologação, 2026-11-30)

Verificado criando e lendo registros de teste na homologação (`TESTE BI - CRIACAO DIRETA`, NUGDG 514; dashboard NUDSB 221), com os registros de teste removidos depois, exceto 514 e 221, que ficaram para revisão.

| Fato | Fonte |
|---|---|
| Entidades do CRUD: `Gadget` = `TSIGDG` (componente), `Dashboard` = `TSIDSB` (tela), `DashboardGadget` = `TSIDSG` (ligação N:N, chave composta manual). Confirmadas por `loadRecords` | H |
| `TSIGDG.NUGDG` e `TSIDSB.NUDSB` são auto-numerados (`TDDTAB.TIPONUMERACAO = 'A'`). `TSIDSG` é manual (`'M'`) | H |
| **`CONFIG` do componente não grava pelo `CRUDServiceProvider.saveRecord`**, nem na inserção nem no update: `status="0"` com mensagem vazia, mesmo com `<gadget/>` ou texto simples. `TITULO`, `CATEGORIA`, `ATIVO` e `DESCRICAO` gravam normalmente | H |
| **Criação de componente com `CONFIG` funciona por `DatasetSP.save`** (JSON): `POST /mge/service.sbr?serviceName=DatasetSP.save&application=GadgetBuilder&outputType=json&resourceID=br.com.sankhya.core.cfg.GadgetBuilder`, corpo `{"serviceName":"DatasetSP.save","requestBody":{"dataSetID":"001","entityName":"Gadget","standAlone":false,"fields":[...],"records":[{"values":{...}}],"crudListener":"br.com.sankhya.modelcore.crudlisteners.GadgetCRUDListener",...}}`. Create: `records` sem `pk`. Update: `records` com `pk` (ex.: `{"NUGDG":"513"}`). Em `values`, a chave é a **posição** do campo em `fields` (0 = NUGDG, 2 = TITULO, 4 = CONFIG, 5 = CATEGORIA, 6 = ATIVO). Resposta: `status:"1"` e `responseBody.result` com a linha, `CONFIG` em base64 | H |
| Create de componente pelo `DatasetSP.save` gravou `CONFIG` de 553 caracteres (NUGDG 514), e o componente renderiza na tela de lançador (grade com dados do `SELECT`) | H (banco e tela) |
| **Dashboard com `LAYOUT` pelo `saveRecord` funciona** (`TSIDSB`, NUDSB 221) e o Sankhya cria a ligação em `TSIDSG` sozinho: o `layout` com `<gadget id="514"/>` gera a linha (221, 514). Um insert manual em `TSIDSG` falha com chave duplicada | H |
| `LAYOUT` de dashboard: `<layout>` → `<container orientacao="V|H" tamanhoRelativo>` → `<gadget id="N"/>` | H (367 componentes e 202 dashboards lidos) |
| Estrutura do `CONFIG`: `<gadget refresh-time>` → `<prompt-parameters>` (`<parameter id metadata>`) → `<level>` → `<grid>` ou `<chart type="column|pizza|line|bar|gauge">`. Fonte: `<expression type="sql" data-source="MGEDS">` com `<metadata>` de `<field name type label mask useFooter visible>` (tipos S, I, D, F, T, C, H). Ações: `<on-click-launcher resource-id>`, `<refresh-details ui-list>`, `<on-click navigate-to>` | H (contagem por tag e atributo em todos os 367) |
| `resource-id` de lançador de dashboard segue `br.com.sankhya.menu.adicional.nuDsb.<NUDSB>` (ex.: `…nuDsb.25`, `…nuDsb.221`) | H |
| **Lançador** (`TSIMNU` não existe nesta base; tabela de gravação não identificada): criado pela tela com `ConfiguracaoMenuSP.incluirAlterarItemMenu` (`item.nuControlePai`, `descricao`, `itemTipo:"L"`, `params:{tipoLancador:"DB", atributo:"221"}`). A árvore vem de `ConfiguracaoMenuSP.montarMenu`, e a consulta por dashboard é `ConfiguracaoMenuSP.getLocalizacaoLancador`. Capturado pela tela, não confirmado no banco | H (serviços) / não verificado (tabela) |
| **`executeQuery` perde acentos em `CONFIG`** (aparece `T?cnico`). Para ler XML com rótulos acentuados, use o `DatasetSP`, que devolve base64 | H |
| Preview de componente (`…dashboard.preview_<NUGDG>`) renderiza só o componente; a tela com todos os componentes é a do lançador do dashboard (`…menu.adicional.nuDsb.<NUDSB>`) | H (tela) |
| **Data em SQL `'YYYY-MM-DD'` é ambígua nesta base**: `DTNEG >= '2024-07-01'` foi lido como 7 de janeiro (494 linhas em vez de ~30 mil) e `'2024-06-30'` deu "valor fora do intervalo"; `CONVERT(DATETIME, '2024-06-30', 23)` também falhou. `'YYYYMMDD'` funciona sempre | H (2026-11-30) |
| O listener do designer (`GadgetCRUDListener`) grava `TSIGDG.TITULO` em maiúsculas | H (2026-11-30) |
| Resource `br.com.sankhya.menu.adicional.nuDsb.<N>` só existe com lançador (sem ele: `CORE_E02875`). `/mge/Dashboard.html5?nuDsb=<N>` abre o dashboard sem lançador | H (tela, 2026-11-30) |
| `ConfiguracaoMenuSP.getLocalizacaoLancador` devolve `nuControle`, `descricao`, `path` e `resourceID` de cada lançador do dashboard; a pasta "BI Móvel" é `nuControle` 4455 no `montarMenu` | H (2026-11-30) |
| Período em gadget: um parâmetro `datePeriod`, referenciado como `:NOME.INI`/`:NOME.FIN`; com `required="false"` e `IS NULL OR`, o gadget abre sem pedir parâmetros. Parâmetro obrigatório sem valor abre o painel "Informe os parâmetros obrigatórios" | H (print, 2026-11-30) |
| Título da grade aceita `<span style='color: …'>`, parâmetros (`:NOME.INI`) e variáveis locais (`$ID` de `<local-vars>`) | H (print, 2026-11-30) |

## 12. Serviços além do CRUD (2026-12-11, homologação de outro ambiente)

Formatos capturados das telas (Central de Notas e Portal de Vendas são Flex: os serviços saíram do `.swf` descompactado) e
conferidos com o pacote (`client.Notes`, `Actions`, `Dictionary`, `Reports`, `Sql.QueryWithParametersAsync`): ciclo
pedido → item (incluir, alterar, excluir) → cabeçalho → confirmar → faturar → dados da baixa → confirmar a nota →
liberação → excluir a nota → cancelar o pedido, com os registros de teste removidos (o pedido cancelado fica na `TGFCAN`).
Referência de cada chamada: `docs/api/` do repositório sankhya-ai.

| Fato | Fonte |
|---|---|
| `CACSP.incluirNota` exige `TIPMOV` no cabeçalho (`CORE_E02670`) e não o deduz da TOP; o item exige `PERCDESC` ("O campo 'Perc. desconto' deve ser informado") | H |
| `CACSP.incluirAlterarItemNota` exige `PERCDESC`, `VLRDESC` e `VLRTOT` (`CORE_E03235/6/8`) | H |
| `CACSP.confirmarNota` responde `status="1"` também quando a confirmação fica presa numa liberação de limite: a nota continua `STATUSNOTA = 'A'` e a resposta traz `<avisos>` e `<liberacoes>`. Confirmação real só pelo `STATUSNOTA` | H |
| `LiberacaoLimitesSP.liberarNegarLimites` com o usuário 0 (SUP) é recusado (`CORE_E03927`) | H |
| `SelecaoDocumentoSP.faturar` exige `<notasComMoeda/>` e, conforme a TOP de destino, a série (`CORE_E02247`). A nota gerada nasce sem confirmar | H |
| `CACSP.cancelarNota` tira a nota da `TGFCAB` e grava na `TGFCAN`; `CACSP.excluirNotas` apaga nota não confirmada com o financeiro e devolve o pedido de origem a pendente | H |
| `ExecQuerySP.execQuery` aceita `?` com `<param type value>` (`I`, `S`, `D` `dd/MM/yyyy`, `IN`); erro de SQL vem com `status="1"` e `<queryExecResult ERRO="..."/>` no corpo | H |
| `VisualizadorRelatorios.visualizarRelatorio` por registro: em XML, `<parametrosPK><parametro nome="PK_NUNOTA" tipo="I" valor="..."/></parametrosPK>` e um `<othersPks><pk nome tipo valor/></othersPks>` por registro. Com `<othersPks><pk><parametro .../></pk></othersPks>` o servidor responde "Erro interno (NPE)". Sem linhas: `CORE_E02500` "Nenhuma página a apresentar" | H |
| Baixa de título (`BaixaFinanceiroSP.baixarTitulo`) não foi reproduzida: a tela usa uma conversação (`conversationId`) e a chamada direta respondeu `status="0"` sem mensagem. `montaDadosBaixa` (leitura) funciona | H |

## 13. Anexos de registros (2026-12-11, homologação de outro ambiente)

Dois mecanismos, conforme a tela; conferidos com o pacote (`client.Attachments`) em nota, OS, item da nota e financeiro,
num registro inexistente e num pedido de teste criado e excluído. Referência: `docs/api/Attach.md`,
`uploadAnexo.mge.md`, `AnexosSP.carregaAnexo.md` e `AnexoSistemaSP.salvar.md` do repositório sankhya-ai.

| Fato | Fonte |
|---|---|
| Aba Anexos = `TSIATA` (entidade `Anexo`), chave `CODATA + TIPO + DESCRICAO + SEQUENCIA + SEQUENCIAPR`. `TIPO N` = nota/pedido (`CODATA = NUNOTA`), `W` = Ordem de Serviço (`NUMOS`), `I` = configuração de impressora. O arquivo fica em `CONTEUDO` | H |
| Arquivo na aba: `GET uploadAnexo.mge?acao=carregar&codata&sequencia&tipo` guarda o registro **na sessão**; `POST uploadAnexo.mge?acao=salvar&isEdit=false` (multipart `descricao` + `conteudo`) grava no último carregado. Resposta HTML 200; erro em `<span class="uploadAnexo-error">` (descrição repetida, sem descrição, arquivo vazio) | H |
| `mge@Attach.load` (`criteria{codata,sequencia,tipoAnexo}`), `Attach.save` (link: `anexo{...,link,ehInclusao,ehArquivoRepositorio}`), `Attach.remove` (`anexo{codata,sequencia,tipo,descricao}`); baixar: `mge@AnexosSP.carregaAnexo` (`attach{entityName,contentField,nameField,pk}`) → `chaveAnexo.valor` → `visualizadorArquivos.mge` | H |
| Clipe = "Anexos do Sistema", `TSIANX` (entidade `AnexoSistema`), ligado por `PKREGISTRO = <chave1>_<chave2>_<Instância>`; arquivo no repositório do servidor (`CHAVEARQUIVO`) | H |
| Arquivo no clipe: `sessionUpload.mge?sessionkey=ANEXO_SISTEMA_<Instância>_<pk>&fitem=S&salvar=S&useCache=N` e `mge@AnexoSistemaSP.salvar` (`params{pkEntity,keySession,nameEntity,description,typeAcess ALL,typeApres GLO,nameAttach,link,fileSelect}`) → `chave.valor` = `NUATTACH`. Sem `fitem`: "[B cannot be cast to ...FileItem". Baixar/excluir: `AnexoSistemaSP.baixar`/`excluir` com `nuAttach, pkEntity, nameEntity, nameAttach, keyAttach` | H |
| Os uploads multipart leem texto e nome do arquivo em **ISO-8859-1**: em UTF-8, "Comprovação" vira "ComprovaÃ§Ã£o" | H |
| Nenhum dos serviços confere se o registro existe. Excluir a nota (`CACSP.excluirNotas`) apaga os anexos dela nas duas tabelas | H |
