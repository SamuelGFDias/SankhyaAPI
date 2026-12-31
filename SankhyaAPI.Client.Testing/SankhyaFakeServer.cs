using System.Text;
using SankhyaAPI.Client.Configuration;
using WireMock.Logging;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace SankhyaAPI.Client.Testing;

/// <summary>
/// Servidor HTTP local que imita o service.sbr do Sankhya. Cada teste sobe o seu, registra as respostas
/// dos serviços que vai chamar e depois inspeciona as requisições recebidas.
/// </summary>
/// <remarks>
/// O cliente espera a URL base com "/mge" (como no servidor real), então os serviços respondem em
/// "/mge/service.sbr?serviceName=...". As respostas imitam o formato do Sankhya: XML em ISO-8859-1 com
/// mensagens de erro em base64, e JSON no executeQuery.
/// </remarks>
public sealed class SankhyaFakeServer : IDisposable
{
    /// <summary>Caminho do serviço <c>service.sbr</c> usado pelo cliente.</summary>
    public const string ServicePath = "/mge/service.sbr";

    /// <summary>Identificador de sessão devolvido pelo login padrão.</summary>
    public const string SessionId = "FAKESESSION123";

    private readonly WireMockServer _server = WireMockServer.Start();
    private readonly Dictionary<int, (bool TemMais, string Entidades)> _paginas = [];
    private int _proximaPagina;

    /// <summary>URL base do servidor fake, já com o sufixo <c>/mge</c>.</summary>
    public string BaseUrl => _server.Url + "/mge";

    /// <summary>
    /// Cria o servidor com o login e o logout padrão já registrados.
    /// </summary>
    public SankhyaFakeServer()
    {
        WithLogin();
        WithLogout();
    }

    /// <summary>
    /// Registra o login com sucesso, usando o identificador de usuário "0" codificado em base64.
    /// </summary>
    /// <param name="sessionId">Identificador de sessão que o login devolve.</param>
    public SankhyaFakeServer WithLogin(string sessionId = SessionId) => WithLoginRawUserId(Base64("0"), sessionId);

    /// <summary>
    /// Login com o conteúdo de &lt;idusu&gt; exatamente como informado (vazio, base64 inválido...).
    /// </summary>
    /// <param name="idusu">Conteúdo bruto do campo &lt;idusu&gt; da resposta.</param>
    /// <param name="sessionId">Identificador de sessão que o login devolve.</param>
    public SankhyaFakeServer WithLoginRawUserId(string idusu, string sessionId = SessionId) =>
        Responder("MobileLoginSP.login",
            Xml("MobileLoginSP.login",
                $"<responseBody><jsessionid>{sessionId}</jsessionid><idusu>{idusu}</idusu><callID>1</callID></responseBody>"));

    /// <summary>
    /// Registra o logout com sucesso.
    /// </summary>
    public SankhyaFakeServer WithLogout() =>
        Responder("MobileLoginSP.logout", Xml("MobileLoginSP.logout", "<responseBody />"));

    /// <summary>
    /// Resposta de loadRecords/saveRecord no formato "f0, f1, ...", na ordem dos campos pedidos.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder, por exemplo <c>CRUDServiceProvider.loadRecords</c>.</param>
    /// <param name="linhas">Uma matriz de valores por entidade retornada.</param>
    public SankhyaFakeServer WithEntities(string serviceName, params string[][] linhas) =>
        Responder(serviceName, Xml(serviceName, $"<responseBody>{Entidades(linhas)}</responseBody>"));

    private static string Entidades(string[][] linhas)
    {
        var entities = new StringBuilder($"<entities total=\"{linhas.Length}\">");
        foreach (string[] linha in linhas)
        {
            entities.Append("<entity>");
            for (int i = 0; i < linha.Length; i++)
                entities.Append($"<f{i}>{linha[i]}</f{i}>");
            entities.Append("</entity>");
        }

        entities.Append("</entities>");
        return entities.ToString();
    }

    /// <summary>
    /// Responde ao serviço com o corpo XML informado, sem nenhuma montagem adicional.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder.</param>
    /// <param name="responseBody">Conteúdo que vai dentro do <c>serviceResponse</c>.</param>
    public SankhyaFakeServer WithRawXml(string serviceName, string responseBody) =>
        Responder(serviceName, Xml(serviceName, responseBody));

    /// <summary>
    /// Responde a um serviço de módulo (<c>mgecom@CACSP.confirmarNota</c>, <c>workflow@ListaTarefaSP.finishTask</c>), que
    /// o cliente chama em <c>/&lt;modulo&gt;/service.sbr</c> com <c>mgeSession</c>, com o corpo XML informado.
    /// </summary>
    /// <param name="module">Módulo, por exemplo <c>mgecom</c> ou <c>workflow</c>.</param>
    /// <param name="serviceName">Nome do serviço sem o prefixo, por exemplo <c>CACSP.confirmarNota</c>.</param>
    /// <param name="responseBody">Conteúdo que vai dentro do <c>serviceResponse</c>.</param>
    /// <param name="status">Valor do atributo <c>status</c>.</param>
    public SankhyaFakeServer WithModuleXml(string module, string serviceName, string responseBody, string status = "1") =>
        Responder(serviceName, XmlStatus(serviceName, status, responseBody), path: $"/{module}/service.sbr");

    /// <summary>
    /// Responde ao serviço (JSON, <c>outputType=json</c>) com o <c>responseBody</c> informado. Para serviço de módulo,
    /// informe <paramref name="module"/>.
    /// </summary>
    /// <param name="serviceName">Nome do serviço sem o prefixo de módulo.</param>
    /// <param name="responseBodyJson">Objeto JSON do <c>responseBody</c>.</param>
    /// <param name="status">Valor de <c>status</c>.</param>
    /// <param name="statusMessage">Valor de <c>statusMessage</c>, em texto puro (como no JSON do Sankhya), quando houver.</param>
    /// <param name="module">Módulo (<c>workflow</c>, <c>mgecom</c>), ou <c>null</c> para o <c>/mge</c>.</param>
    /// <param name="extraJson">Propriedades a mais no objeto raiz (sem chaves externas), por exemplo <c>"clientEvents":[...]</c>.</param>
    public SankhyaFakeServer WithJson(
        string serviceName,
        string responseBodyJson = "{}",
        string status = "1",
        string? statusMessage = null,
        string? module = null,
        string? extraJson = null)
    {
        string message = statusMessage == null ? "" : $",\"statusMessage\":\"{System.Text.Json.JsonEncodedText.Encode(statusMessage)}\"";
        string extra = extraJson == null ? "" : "," + extraJson;
        return Responder(serviceName,
            $$$"""{"serviceName":"{{{serviceName}}}","status":"{{{status}}}","pendingPrinting":"false"{{{message}}},"responseBody":{{{responseBodyJson}}}{{{extra}}}}""",
            "application/json",
            path: module == null ? ServicePath : $"/{module}/service.sbr");
    }

    /// <summary>
    /// Aceita o upload para a sessão (<c>sessionUpload.mge</c>), que o Sankhya responde com uma página HTML.
    /// </summary>
    public SankhyaFakeServer WithSessionUpload()
    {
        _server.Given(Request.Create().WithPath("/mge/sessionUpload.mge").UsingPost())
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/html").WithBody("<html>Anexos</html>"));
        return this;
    }

    /// <summary>
    /// Página de anexo de arquivo (<c>uploadAnexo.mge</c>, aba Anexos da nota e da OS): o passo <c>carregar</c> (GET) e o
    /// <c>salvar</c> (POST), que o Sankhya responde com HTML em ISO-8859-1. Com <paramref name="error"/>, o <c>salvar</c>
    /// devolve a mensagem no <c>span.uploadAnexo-error</c>, como a página real.
    /// </summary>
    /// <param name="error">Mensagem de recusa (por exemplo "Já existe um anexo com essa descrição."), ou <c>null</c>.</param>
    public SankhyaFakeServer WithAttachmentUploadPage(string? error = null)
    {
        string body = error == null
                          ? "<html><form action=\"uploadAnexo.mge?acao=salvar&isEdit=false\"></form></html>"
                          : $"<html><span class=\"uploadAnexo-error\">{System.Net.WebUtility.HtmlEncode(error)}</span></html>";
        _server.Given(Request.Create().WithPath("/mge/uploadAnexo.mge").UsingAnyMethod())
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/html;charset=ISO-8859-1").WithBody(body, encoding: Encoding.Latin1));
        return this;
    }

    /// <summary>
    /// Download de um arquivo preparado na sessão (<c>visualizadorArquivos.mge</c>) pela chave.
    /// </summary>
    /// <param name="chave">Valor de <c>chaveArquivo</c>.</param>
    /// <param name="conteudo">Bytes devolvidos.</param>
    /// <param name="contentType">Media type devolvido.</param>
    public SankhyaFakeServer WithFileDownload(string chave, byte[] conteudo, string contentType = "application/octet-stream")
    {
        _server.Given(Request.Create().WithPath("/mge/visualizadorArquivos.mge").WithParam("chaveArquivo", chave).UsingPost())
               .RespondWith(Response.Create().WithHeader("Content-Type", contentType).WithBody(conteudo));
        return this;
    }

    /// <summary>
    /// Resposta XML com o status e o conteúdo informados, para exercitar combinações de status e mensagem.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder.</param>
    /// <param name="status">Valor do atributo <c>status</c> da resposta.</param>
    /// <param name="conteudo">Conteúdo que vai dentro do <c>serviceResponse</c>.</param>
    public SankhyaFakeServer WithStatus(string serviceName, string status, string conteudo = "") =>
        Responder(serviceName, XmlStatus(serviceName, status, conteudo));

    private static string XmlStatus(string serviceName, string status, string conteudo) =>
        $"""<?xml version="1.0" encoding="ISO-8859-1"?><serviceResponse serviceName="{serviceName}" status="{status}" pendingPrinting="false">{conteudo}</serviceResponse>""";

    /// <summary>
    /// Codifica o texto em base64 no charset ISO-8859-1, como o Sankhya faz com as mensagens de erro.
    /// </summary>
    /// <param name="texto">Texto a codificar.</param>
    public static string Base64(string texto) => Convert.ToBase64String(Encoding.Latin1.GetBytes(texto));

    /// <summary>
    /// Responde ao serviço com status de erro e a mensagem informada, codificada em base64 dentro de CDATA.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder.</param>
    /// <param name="mensagem">Mensagem de erro devolvida pelo Sankhya.</param>
    public SankhyaFakeServer WithError(string serviceName, string mensagem) =>
        Responder(serviceName,
            $"""<?xml version="1.0" encoding="ISO-8859-1"?><serviceResponse serviceName="{serviceName}" status="0" pendingPrinting="false"><statusMessage><![CDATA[{Base64(mensagem)}]]></statusMessage></serviceResponse>""");

    /// <summary>
    /// Responde ao executeQuery (JSON) com os metadados e as linhas informados.
    /// </summary>
    /// <param name="fieldsMetadataJson">Conteúdo JSON de <c>fieldsMetadata</c>, sem as chaves externas.</param>
    /// <param name="rowsJson">Conteúdo JSON do array <c>rows</c>.</param>
    /// <param name="burstLimit">Se <c>true</c>, sinaliza que a consulta atingiu o limite de linhas.</param>
    public SankhyaFakeServer WithQuery(string fieldsMetadataJson, string rowsJson, bool burstLimit = false) =>
        Responder("DbExplorerSP.executeQuery",
            $$$"""{"serviceName":"DbExplorerSP.executeQuery","status":"1","pendingPrinting":"false","responseBody":{"fieldsMetadata":{{{fieldsMetadataJson}}},"rows":{{{rowsJson}}},"burstLimit":{{{(burstLimit ? "true" : "false")}}}}}""",
            "application/json");

    /// <summary>
    /// Responde ao executeQuery (JSON) com status de erro e a mensagem informada.
    /// </summary>
    /// <param name="mensagem">Mensagem de erro devolvida pelo Sankhya.</param>
    public SankhyaFakeServer WithQueryError(string mensagem) =>
        Responder("DbExplorerSP.executeQuery",
            $$$"""{"serviceName":"DbExplorerSP.executeQuery","status":"0","pendingPrinting":"false","statusMessage":"{{{mensagem}}}"}""",
            "application/json");

    /// <summary>
    /// Login que devolve uma sessão diferente a cada chamada, na ordem informada (a última se repete), para conferir
    /// que a operação repetida depois de renovar a sessão usa o id novo.
    /// </summary>
    public SankhyaFakeServer WithLoginSequence(params string[] sessionIds)
    {
        ArgumentNullException.ThrowIfNull(sessionIds);
        if (sessionIds.Length == 0) throw new ArgumentException("Informe ao menos um id de sessão.", nameof(sessionIds));

        // Contador próprio em vez de cenário do WireMock: o estado do cenário não é atômico, e logins em paralelo
        // recebiam o mesmo id.
        int proximo = -1;
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", "MobileLoginSP.login").UsingPost())
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(_ =>
                                    {
                                        int i = Math.Min(Interlocked.Increment(ref proximo), sessionIds.Length - 1);
                                        return Xml("MobileLoginSP.login",
                                            $"<responseBody><jsessionid>{sessionIds[i]}</jsessionid><idusu>{Base64("0")}</idusu></responseBody>");
                                    }, encoding: Encoding.Latin1));
        return this;
    }

    /// <summary>
    /// Responde <c>status="3"</c> (sessão expirada) na primeira chamada ao serviço e a resposta normal de entidades depois.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder.</param>
    /// <param name="linhas">Uma matriz de valores por entidade retornada na segunda chamada.</param>
    public SankhyaFakeServer WithSessionExpiredOnce(string serviceName, params string[][] linhas)
    {
        string cenario = "expira-" + serviceName;
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", serviceName).UsingPost())
               .InScenario(cenario).WillSetStateTo("renovada")
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(XmlStatus(serviceName, "3", $"<statusMessage><![CDATA[{Base64("Não autorizado.")}]]></statusMessage>"), encoding: Encoding.Latin1));
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", serviceName).UsingPost())
               .InScenario(cenario).WhenStateIs("renovada")
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(Xml(serviceName, $"<responseBody>{Entidades(linhas)}</responseBody>"), encoding: Encoding.Latin1));
        return this;
    }

    /// <summary>
    /// Resposta de entidades com atraso, para testar cancelamento e timeout.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder com atraso.</param>
    /// <param name="atraso">Tempo que o servidor espera antes de responder.</param>
    /// <remarks>
    /// Substitui o que foi registrado antes para o mesmo serviço e responde sem registros. Para atrasar uma resposta
    /// com registros, use a sobrecarga que recebe as linhas. A chamada só aparece em <see cref="Calls"/> depois que o
    /// atraso termina.
    /// </remarks>
    public SankhyaFakeServer WithDelay(string serviceName, TimeSpan atraso) => WithDelay(serviceName, atraso, []);

    /// <summary>
    /// Resposta de entidades com atraso e com os registros informados.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder com atraso.</param>
    /// <param name="atraso">Tempo que o servidor espera antes de responder.</param>
    /// <param name="linhas">Uma matriz de valores por entidade, na ordem dos campos do mapa.</param>
    public SankhyaFakeServer WithDelay(string serviceName, TimeSpan atraso, params string[][] linhas)
    {
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", serviceName).UsingPost())
               .RespondWith(Response.Create().WithDelay(atraso).WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(Xml(serviceName, linhas.Length == 0 ? "<responseBody />" : $"<responseBody>{Entidades(linhas)}</responseBody>"),
                                              encoding: Encoding.Latin1));
        return this;
    }

    /// <summary>
    /// Relatório: o visualizarRelatorio devolve a chave e o visualizadorArquivos.mge devolve o conteúdo.
    /// </summary>
    /// <param name="chave">Chave do arquivo gerado pelo relatório.</param>
    /// <param name="conteudo">Bytes do arquivo devolvido pelo download.</param>
    /// <param name="contentType">Media type do arquivo devolvido.</param>
    public SankhyaFakeServer WithReport(string chave, byte[] conteudo, string contentType = "application/pdf")
    {
        Responder("VisualizadorRelatorios.visualizarRelatorio",
            Xml("VisualizadorRelatorios.visualizarRelatorio",
                $"<responseBody><chave valor=\"{chave}\" contentType=\"{contentType}\" format=\"pdf\" permiteExportar=\"S\" canSendViaEmail=\"N\" /></responseBody>"));
        _server.Given(Request.Create().WithPath("/mge/visualizadorArquivos.mge").WithParam("chaveArquivo", chave).UsingPost())
               .RespondWith(Response.Create().WithHeader("Content-Type", contentType).WithBody(conteudo));
        return this;
    }

    /// <summary>
    /// Resposta de uma página do loadRecords (casa pelo <c>offsetPage</c> do pedido).
    /// </summary>
    /// <remarks>
    /// Atende também o <c>StreamAsync</c> que lê pela chave, sem <c>offsetPage</c>: as páginas saem em sequência, uma
    /// por chamada, e a leitura recomeça da página 0 depois de uma com <paramref name="temMais"/> falso. Nesse caso,
    /// não misture leituras simultâneas.
    /// </remarks>
    /// <param name="pagina">Número da página (<c>offsetPage</c>) que esta resposta atende.</param>
    /// <param name="temMais"><c>true</c> para sinalizar que existem mais páginas (<c>hasMoreResult</c>).</param>
    /// <param name="linhas">Uma matriz de valores por entidade retornada na página.</param>
    public SankhyaFakeServer WithPage(int pagina, bool temMais, params string[][] linhas)
    {
        string entities = Entidades(linhas).Replace("<entities ", $"<entities hasMoreResult=\"{(temMais ? "true" : "false")}\" offsetPage=\"{pagina}\" ");
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", "CRUDServiceProvider.loadRecords").UsingPost()
                             .WithBody(new WireMock.Matchers.WildcardMatcher($"*offsetPage=\"{pagina}\"*")))
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(Xml("CRUDServiceProvider.loadRecords", $"<responseBody>{entities}</responseBody>"), encoding: Encoding.Latin1));

        _paginas[pagina] = (temMais, Entidades(linhas).Replace("<entities ", temMais ? $"<entities limitedResultSize=\"{linhas.Length}\" " : "<entities "));
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", "CRUDServiceProvider.loadRecords").UsingPost()
                             .WithBody((string? corpo) => corpo != null && corpo.Contains("disableRowsLimit=\"false\"") && !corpo.Contains("offsetPage=")))
               .RespondWith(Response.Create().WithHeader("Content-Type", "text/xml; charset=ISO-8859-1")
                                    .WithBody(_ => Xml("CRUDServiceProvider.loadRecords", $"<responseBody>{ProximaPagina()}</responseBody>"), encoding: Encoding.Latin1));
        return this;
    }

    private string ProximaPagina()
    {
        lock (_paginas)
        {
            if (!_paginas.TryGetValue(_proximaPagina, out (bool TemMais, string Entidades) pagina)) pagina = (false, Entidades([]));
            _proximaPagina = pagina.TemMais ? _proximaPagina + 1 : 0;
            return pagina.Entidades;
        }
    }

    /// <summary>
    /// executeQuery que responde conforme o SQL contenha o trecho informado (para a consulta paginada).
    /// </summary>
    /// <param name="trechoDoSql">Trecho que precisa aparecer no SQL enviado para esta resposta ser usada.</param>
    /// <param name="fieldsMetadataJson">Conteúdo JSON de <c>fieldsMetadata</c>, sem as chaves externas.</param>
    /// <param name="rowsJson">Conteúdo JSON do array <c>rows</c>.</param>
    public SankhyaFakeServer WithQueryWhen(string trechoDoSql, string fieldsMetadataJson, string rowsJson)
    {
        _server.Given(Request.Create().WithPath(ServicePath).WithParam("serviceName", "DbExplorerSP.executeQuery").UsingPost()
                             .WithBody(new WireMock.Matchers.WildcardMatcher($"*{trechoDoSql}*")))
               .RespondWith(Response.Create().WithHeader("Content-Type", "application/json; charset=UTF-8")
                                    .WithBody($$$"""{"serviceName":"DbExplorerSP.executeQuery","status":"1","responseBody":{"fieldsMetadata":{{{fieldsMetadataJson}}},"rows":{{{rowsJson}}},"burstLimit":false}}"""));
        return this;
    }

    /// <summary>
    /// Responde ao serviço com um status HTTP de erro (ou outro) e corpo vazio em texto puro.
    /// </summary>
    /// <param name="serviceName">Nome do serviço a responder.</param>
    /// <param name="status">Código HTTP da resposta.</param>
    public SankhyaFakeServer WithHttpStatus(string serviceName, int status) =>
        Responder(serviceName, "", "text/plain", status);

    /// <summary>
    /// Requisições recebidas para o serviço informado, na ordem de chegada.
    /// </summary>
    /// <param name="serviceName">Nome do serviço cujas requisições interessam.</param>
    public IReadOnlyList<ILogEntry> Calls(string serviceName) =>
        _server.LogEntries
               .Where(e => e.RequestMessage?.Query?.TryGetValue("serviceName", out var v) == true
                        && v.Contains(serviceName))
               .ToList();

    /// <summary>
    /// Todas as requisições recebidas, de qualquer serviço, na ordem de chegada.
    /// </summary>
    public IReadOnlyList<ILogEntry> AllCalls => _server.LogEntries.ToList();

    /// <summary>
    /// Para o servidor HTTP fake.
    /// </summary>
    public void Dispose() => _server.Stop();

    private SankhyaFakeServer Responder(string serviceName, string body, string contentType = "text/xml", int status = 200, string path = ServicePath)
    {
        _server.Given(Request.Create().WithPath(path).WithParam("serviceName", serviceName).UsingPost())
               .RespondWith(Response.Create()
                                    .WithStatusCode(status)
                                    .WithHeader("Content-Type", contentType + "; charset=ISO-8859-1")
                                    .WithBody(body, encoding: Encoding.Latin1));
        return this;
    }

    private static string Xml(string serviceName, string responseBody) =>
        $"""<?xml version="1.0" encoding="ISO-8859-1"?><serviceResponse serviceName="{serviceName}" status="1" pendingPrinting="false" transactionId="T1">{responseBody}</serviceResponse>""";
}

/// <summary>
/// Atalhos de extensão para criar clientes apontados para o servidor fake.
/// </summary>
public static class SankhyaFakeServerExtensions
{
    /// <summary>
    /// Cria um cliente apontando para o servidor fake. Por padrão, uma sessão por operação (login e logout em cada chamada).
    /// </summary>
    /// <param name="fake">Servidor fake que recebe as requisições do cliente.</param>
    /// <param name="mode">Modo de sessão do cliente.</param>
    /// <param name="maxRetries">Número máximo de novas tentativas do cliente.</param>
    /// <param name="configure">Ajuste das opções antes de criar o cliente (ex.: <c>o =&gt; o.VerifyExistenceOnUpdate = false</c>).</param>
    public static SankhyaClient CreateClient(
        this SankhyaFakeServer fake,
        SessionMode mode = SessionMode.PerOperation,
        int maxRetries = 2,
        Action<SankhyaClientOptions>? configure = null)
    {
        var options = new SankhyaClientOptions
        {
            BaseUrl = fake.BaseUrl, Usuario = "usuario", Senha = "senha", AllowHttp = true, SessionMode = mode, MaxRetries = maxRetries
        };
        configure?.Invoke(options);
        return SankhyaClient.Create(options);
    }
}
