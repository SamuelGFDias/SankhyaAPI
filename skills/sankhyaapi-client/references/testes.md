# Testes da integração

Use o pacote `SankhyaAPI.Client.Testing` (WireMock.Net). Ele traz um Sankhya fake local que fala o mesmo protocolo: XML em ISO-8859-1, mensagens em base64, status 0, 1 e 3, e executeQuery em JSON.

```bash
dotnet add <ProjetoDeTestes> package SankhyaAPI.Client.Testing
```

```csharp
using SankhyaAPI.Client;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Mapping;
using SankhyaAPI.Client.Testing;

public class Pedido
{
    public long? NuNota { get; set; }
    public string? Observacao { get; set; }
}

public sealed class PedidoMap : SankhyaEntityMap<Pedido>
{
    public PedidoMap()
    {
        Entity("CabecalhoNota");
        Key(x => x.NuNota, "NUNOTA").AutoNumbered();
        Property(x => x.Observacao, "OBSERVACAO");
    }
}

public class PedidoServiceTests : IDisposable
{
    private readonly SankhyaFakeServer _fake = new();      // login e logout já respondem
    public PedidoServiceTests() => SankhyaMaps.Register<PedidoMap>();
    public void Dispose() => _fake.Dispose();

    [Fact]
    public async Task Regra_de_negocio_vira_422()
    {
        _fake.WithError("CRUDServiceProvider.saveRecord", "Pedido bloqueado: cliente com títulos vencidos.");
        await using SankhyaClient cliente = _fake.CreateClient();

        var ex = await Assert.ThrowsAsync<SankhyaBusinessRuleException>(
            () => cliente.Repository<Pedido>().CreateAsync(new Pedido { Observacao = "urgente" }));

        Assert.Equal("Pedido bloqueado: cliente com títulos vencidos.", ex.Message);
        Assert.Equal(422, (int)ex.SuggestedHttpStatus);
        string corpo = _fake.Calls("CRUDServiceProvider.saveRecord").Single().RequestMessage!.Body!;
        Assert.Contains("<OBSERVACAO>", corpo);   // campo nulo não vai no envelope: preencha o que for conferir
    }
}
```

## Nomes de serviço

| Operação | `serviceName` |
|---|---|
| login / logout | `MobileLoginSP.login` / `MobileLoginSP.logout` (já registrados pelo construtor) |
| consulta, `GetAsync`, conferência de existência do update | `CRUDServiceProvider.loadRecords` |
| insert e update | `CRUDServiceProvider.saveRecord` |
| delete | `CRUDServiceProvider.removeRecord` (sucesso: `WithEntities("CRUDServiceProvider.removeRecord")`, sem linhas) |
| SQL cru | `DbExplorerSP.executeQuery` (use `WithQuery`) |

## Métodos do fake

| Método | Para quê |
|---|---|
| `WithEntities(servico, params string[][] linhas)` | resposta de loadRecords/saveRecord. Cada array é **uma linha**, com os valores na ordem dos campos do mapa; não há linha de cabeçalho. Ex.: `WithEntities(servico, ["42", "Ana"], ["43", "Bia"])` |
| `WithRawXml(servico, "<responseBody>...</responseBody>")` | resposta livre (ex.: com `<metadata>`) |
| `WithError(servico, mensagem)` / `WithStatus(servico, status, conteudo)` | erro do Sankhya (status 0, 3...) |
| `WithQuery(metadataJson, rowsJson, burstLimit = false)` | executeQuery. Cada item do metadado precisa de `name` e `order` (sem `order`, o cliente lança `KeyNotFoundException`); as linhas são arrays na mesma ordem. Ex.: `WithQuery("""[{"name":"CODPARC","order":1,"userType":"I"},{"name":"NOMEPARC","order":2,"userType":"S"}]""", """[[1,"Ana"]]""")`. `burstLimit: true` simula o corte de 5000 linhas |
| `WithQueryError(mensagem)` / `WithQueryWhen(trechoDoSql, metadataJson, rowsJson)` | executeQuery com erro / resposta só quando o SQL contém o trecho |
| `WithPage(pagina, temMais, linhas...)` | paginação do loadRecords: `ToPageAsync`/`FindPageAsync` (casa pelo número da página) e `StreamAsync` (as páginas saem em sequência; não misture leituras simultâneas) |
| `WithSessionExpiredOnce(servico, linhas...)` / `WithLoginSequence("S1", "S2")` | renovação de sessão (a sequência entrega um id por login, o último se repete) |
| `WithReport(chave, bytes)` | relatório |
| `WithDelay(servico, tempo)` / `WithDelay(servico, tempo, linhas...)` | timeout e cancelamento. **Substitui** o que foi registrado antes para o serviço; sem linhas, responde vazio. A chamada só aparece em `Calls` depois que o atraso termina |
| `WithHttpStatus(servico, 503)` | falha de transporte |
| `Calls(servico)` / `AllCalls` | requisições recebidas (corpo, cookie). O corpo do executeQuery é JSON: desserialize e confira `requestBody.sql` (no texto cru, o apóstrofo aparece como `'`) |
| `BaseUrl` | URL do fake, já com `/mge` (para apontar uma aplicação com DI) |
| `CreateClient(mode = PerOperation, maxRetries = 2, configure)` | cliente apontado para o fake. O padrão é `PerOperation`, diferente do `Shared` da aplicação. Ex.: `configure: o => o.VerifyExistenceOnUpdate = false` quando o teste não registra a consulta de existência do update |

`SankhyaMapAssert.RoundTrip(exemplo)` confere a ida e volta de um mapa sem servidor. Ele monta um insert: deixe vazia a chave `AutoNumbered()`.

Lembre-se: com `VerifyExistenceOnUpdate` ligado (o padrão), todo update faz antes um loadRecords das chaves. No teste, registre `WithEntities("CRUDServiceProvider.loadRecords", ["<chave>"])` ou desligue a opção no `CreateClient`.

## Aplicação com DI (`WebApplicationFactory`)

```csharp
public class PedidosApiTests : IClassFixture<WebApplicationFactory<Program>>, IDisposable
{
    private readonly SankhyaFakeServer _fake = new();
    private readonly HttpClient _http;

    public PedidosApiTests(WebApplicationFactory<Program> factory) =>
        _http = factory.WithWebHostBuilder(b => b
            .UseSetting("Sankhya:BaseUrl", _fake.BaseUrl)
            .UseSetting("Sankhya:Usuario", "teste")
            .UseSetting("Sankhya:Senha", "teste")
            .UseSetting("Sankhya:AllowHttp", "true")).CreateClient();

    public void Dispose() => _fake.Dispose();
}
```

Em minimal API, declare `public partial class Program;` no fim do `Program.cs` para a fábrica enxergar o tipo. Um fake por classe de teste: as respostas registradas valem para todas as chamadas.

## Contra um Sankhya de homologação

Teste real é opt-in: leia as credenciais de variável de ambiente ou de um arquivo fora do repositório (permissão 600). Sem elas, o teste fica como *skipped*. Escreva só em tabela de teste (por exemplo, uma `AD_` criada para isso) e apague o que criar num `finally`.
