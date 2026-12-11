using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SankhyaAPI.Client.Configuration;
using SankhyaAPI.Client.Diagnostics;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Transport;

/// <summary>
/// Nomes dos serviços do <c>service.sbr</c> usados pelo pacote.
/// </summary>
public static class SankhyaServices
{
    public const string Login = "MobileLoginSP.login";
    public const string Logout = "MobileLoginSP.logout";
    public const string LoadRecords = "CRUDServiceProvider.loadRecords";
    public const string SaveRecord = "CRUDServiceProvider.saveRecord";
    public const string RemoveRecord = "CRUDServiceProvider.removeRecord";
    public const string ExecuteQuery = "DbExplorerSP.executeQuery";
    public const string Report = "VisualizadorRelatorios.visualizarRelatorio";
    public const string ReportParameters = "VisualizadorRelatorios.requisitarParametros";
    public const string ReportsForInstance = "VisualizadorRelatorios.getRelatoriosDisponiveisPorInstancia";
    public const string ExecQuery = "ExecQuerySP.execQuery";
    public const string GetActions = "ActionButtonsSP.getActions";
    public const string ExecuteJava = "ActionButtonsSP.executeJava";
    public const string DatasetSave = "DatasetSP.save";
    public const string DatasetRemove = "DatasetSP.removeRecord";

    // Notas e pedidos: CACSP e SelecaoDocumentoSP só existem no módulo mgecom (no /mge: "Nenhum provedor foi encontrado").
    public const string NoteCreate = "mgecom@CACSP.incluirNota";
    public const string NoteHeaderSave = "mgecom@CACSP.incluirAlterarCabecalhoNota";
    public const string NoteItemSave = "mgecom@CACSP.incluirAlterarItemNota";
    public const string NoteItemDelete = "mgecom@CACSP.excluirItemNota";
    public const string NoteConfirm = "mgecom@CACSP.confirmarNota";
    public const string NotesDelete = "mgecom@CACSP.excluirNotas";
    public const string NoteCancel = "mgecom@CACSP.cancelarNota";
    public const string Invoice = "mgecom@SelecaoDocumentoSP.faturar";
    public const string ReleaseDecide = "LiberacaoLimitesSP.liberarNegarLimites";
    public const string SettlementData = "BaixaFinanceiroSP.montaDadosBaixa";

    // Sankhya Flow: módulo workflow.
    public const string FlowStart = "workflow@ListaTarefaSP.startProcess";
    public const string FlowAssign = "workflow@ListaTarefaSP.setAssigneeTask";
    public const string FlowFinish = "workflow@ListaTarefaSP.finishTask";
    public const string FlowCancel = "workflow@AcompanhamentoSolicitacoesSP.cancelarSolicitacao";

    /// <summary>
    /// Nome do serviço sem o prefixo de módulo (<c>mgecom@CACSP.confirmarNota</c> vira <c>CACSP.confirmarNota</c>).
    /// </summary>
    public static string NameOf(string serviceName) => SankhyaRoute.Parse(serviceName).Name;
}

/// <summary>
/// Onde o serviço roda. <c>"modulo@Servico"</c> (por exemplo <c>mgecom@CACSP.confirmarNota</c> ou
/// <c>workflow@ListaTarefaSP.finishTask</c>) vai para <c>/modulo/service.sbr</c>, ao lado do <c>/mge</c>, com a sessão do
/// <c>/mge</c> no parâmetro <c>mgeSession</c>, como as telas fazem. Sem prefixo (ou <c>mge@</c>), fica no <c>/mge</c>.
/// </summary>
internal readonly record struct SankhyaRoute(string? Module, string Name)
{
    public static SankhyaRoute Parse(string serviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        int at = serviceName.IndexOf('@');
        if (at < 0) return new SankhyaRoute(null, serviceName);

        string module = serviceName[..at];
        string name = serviceName[(at + 1)..];
        if (module.Length == 0 || !module.All(char.IsAsciiLetterOrDigit) || name.Length == 0)
            throw new ArgumentException($"Serviço inválido: '{serviceName}'. Use 'modulo@Servico.metodo', por exemplo 'mgecom@CACSP.confirmarNota'.", nameof(serviceName));
        return new SankhyaRoute(string.Equals(module, "mge", StringComparison.OrdinalIgnoreCase) ? null : module.ToLowerInvariant(), name);
    }

    public string Path(string? sessionId, bool json)
    {
        string output = json ? "&outputType=json" : "";
        if (Module == null) return $"service.sbr?serviceName={Name}{output}";
        if (sessionId == null)
            throw new InvalidOperationException($"O serviço {Module}@{Name} roda no módulo '{Module}' e precisa da sessão do /mge (mgeSession).");
        return $"../{Module}/service.sbr?serviceName={Name}{output}&mgeSession={Uri.EscapeDataString(sessionId)}";
    }
}

/// <summary>
/// Resposta XML já validada (status 1, ou 2 = sucesso com mensagem em <see cref="Message"/>). <see cref="ResponseBody"/> é o elemento <c>&lt;responseBody&gt;</c>, quando há.
/// </summary>
public sealed record SankhyaXmlResponse(string ServiceName, string? Status, string? Message, XElement? ResponseBody);

/// <summary>
/// Chamadas cruas ao <c>service.sbr</c>: monta o envelope, envia, valida o <c>status</c> e devolve o corpo.
/// Use para serviços que o pacote não cobre; o resto da API é construído sobre ela.
/// </summary>
public interface ISankhyaTransport
{
    /// <summary>
    /// Envia <c>&lt;serviceRequest serviceName="..."&gt;&lt;requestBody&gt;...&lt;/requestBody&gt;&lt;/serviceRequest&gt;</c>
    /// com os elementos informados dentro do <c>requestBody</c>. <paramref name="serviceName"/> aceita o prefixo de módulo
    /// (<c>mgecom@CACSP.confirmarNota</c>, <c>workflow@ListaTarefaSP.finishTask</c>): a chamada vai para o módulo, com a
    /// sessão do <c>/mge</c> em <c>mgeSession</c>.
    /// </summary>
    /// <param name="idempotent">Se a operação pode ser repetida em falha transitória de transporte.</param>
    /// <exception cref="SankhyaException">O Sankhya respondeu com status diferente de 1 e 2 (2 = sucesso com mensagem).</exception>
    /// <exception cref="SankhyaTransportException">Falha HTTP, tempo esgotado ou resposta ilegível.</exception>
    Task<SankhyaXmlResponse> SendXmlAsync(
        string serviceName,
        IEnumerable<XElement> requestBody,
        string? sessionId,
        bool idempotent,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Envia o envelope JSON (<c>outputType=json</c>) e devolve o documento da resposta, já validado. Descarte o documento.
    /// Aceita o prefixo de módulo, como <see cref="SendXmlAsync"/>.
    /// </summary>
    Task<JsonDocument> SendJsonAsync(
        string serviceName,
        Action<Utf8JsonWriter> writeRequestBody,
        string? sessionId,
        bool idempotent,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Baixa um arquivo de uma rota relativa à URL base (por exemplo <c>visualizadorArquivos.mge?...</c>).
    /// O conteúdo é copiado para memória antes de devolver.
    /// </summary>
    Task<Stream> DownloadAsync(string relativePath, string sessionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Operações do transporte padrão que não fazem parte de <see cref="ISankhyaTransport"/> (para não quebrar quem o
/// implementa): JSON sem a validação de status (botões de ação leem o status 0 e os clientEvents) e upload para a sessão.
/// </summary>
internal interface ISankhyaTransportExtras
{
    /// <summary>
    /// Como <see cref="ISankhyaTransport.SendJsonAsync"/>, mas só o status 3 (sessão expirada) vira exceção: o chamador lê
    /// o status e a mensagem.
    /// </summary>
    Task<JsonDocument> SendJsonUncheckedAsync(
        string serviceName,
        Action<Utf8JsonWriter> writeRequestBody,
        string sessionId,
        CancellationToken cancellationToken);

    /// <summary>
    /// <c>sessionUpload.mge</c>: guarda o arquivo na sessão, para o próximo <c>DatasetSP.save</c> com o marcador
    /// <c>$file.session.key{chave}</c>.
    /// </summary>
    Task UploadAsync(string sessionKey, ReadOnlyMemory<byte> content, string fileName, bool asFileItem, string sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// GET (sem <paramref name="content"/>) ou POST numa página <c>.mge</c> da sessão (por exemplo <c>uploadAnexo.mge</c>);
    /// devolve o HTML no charset da resposta.
    /// </summary>
    Task<string> SendPageAsync(string relativePath, HttpContent? content, string sessionId, CancellationToken cancellationToken);
}

internal sealed class SankhyaTransport : ISankhyaTransport, ISankhyaTransportExtras
{
    internal const string HttpClientName = "SankhyaAPI.Client";

    private static readonly XmlWriterSettings WriterSettings = new()
    {
        Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false, Indent = false
    };

    private readonly HttpClient _http;
    private readonly SankhyaClientOptions _options;
    private readonly ILogger _logger;

    public SankhyaTransport(HttpClient http, SankhyaClientOptions options, ILogger<SankhyaTransport>? logger = null)
    {
        _http = http;
        _options = options;
        _logger = logger ?? NullLogger<SankhyaTransport>.Instance;
        _http.BaseAddress ??= options.ServiceBaseUri;
    }

    /// <summary>
    /// Handler sem <c>CookieContainer</c>: a sessão só vai no header que o pacote monta, então um cookie de uma
    /// sessão nunca vaza para outra.
    /// </summary>
    internal static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        UseCookies = false, AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    public async Task<SankhyaXmlResponse> SendXmlAsync(
        string serviceName,
        IEnumerable<XElement> requestBody,
        string? sessionId,
        bool idempotent,
        CancellationToken cancellationToken = default)
    {
        SankhyaRoute route = SankhyaRoute.Parse(serviceName);
        serviceName = route.Name;
        var envelope = new XElement("serviceRequest", new XAttribute("serviceName", serviceName), new XElement("requestBody", requestBody));
        byte[] body = Serialize(envelope);

        XDocument document = await SendAsync(
            serviceName,
            () => new ByteArrayContent(body) { Headers = { { "Content-Type", "text/xml; charset=UTF-8" } } },
            route.Path(sessionId, json: false),
            sessionId,
            idempotent,
            ReadXmlAsync,
            cancellationToken);

        XElement root = document.Root ?? throw new HttpRequestException("A resposta do Sankhya veio sem conteúdo XML.");
        string? status = root.Attribute("status")?.Value;
        string? message = SankhyaText.DecodeBase64(root.Element("statusMessage")?.Value);
        XElement? tsError = root.Element("tsError");
        string? tsErrorCode = tsError?.Attribute("tsErrorCode")?.Value;
        message ??= SankhyaText.DecodeBase64(tsError?.Element("statusMessage")?.Value);

        SankhyaResponses.EnsureSuccess(serviceName, status, message, tsErrorCode);
        return new SankhyaXmlResponse(serviceName, status, message, root.Element("responseBody"));
    }

    public Task<JsonDocument> SendJsonAsync(
        string serviceName,
        Action<Utf8JsonWriter> writeRequestBody,
        string? sessionId,
        bool idempotent,
        CancellationToken cancellationToken = default) =>
        SendJsonCoreAsync(serviceName, writeRequestBody, sessionId, idempotent, checkStatus: true, cancellationToken);

    public Task<JsonDocument> SendJsonUncheckedAsync(
        string serviceName,
        Action<Utf8JsonWriter> writeRequestBody,
        string sessionId,
        CancellationToken cancellationToken) =>
        SendJsonCoreAsync(serviceName, writeRequestBody, sessionId, idempotent: false, checkStatus: false, cancellationToken);

    private async Task<JsonDocument> SendJsonCoreAsync(
        string serviceName,
        Action<Utf8JsonWriter> writeRequestBody,
        string? sessionId,
        bool idempotent,
        bool checkStatus,
        CancellationToken cancellationToken)
    {
        SankhyaRoute route = SankhyaRoute.Parse(serviceName);
        serviceName = route.Name;
        byte[] body = SerializeJson(serviceName, writeRequestBody);

        JsonDocument document = await SendAsync(
            serviceName,
            () => new ByteArrayContent(body) { Headers = { { "Content-Type", "application/json; charset=UTF-8" } } },
            route.Path(sessionId, json: true),
            sessionId,
            idempotent,
            // Lido como texto: respeita o charset do Content-Type em vez de supor UTF-8.
            async (content, ct) => JsonDocument.Parse(await content.ReadAsStringAsync(ct)),
            cancellationToken);

        try
        {
            (string? status, string? message, string? tsErrorCode) = SankhyaResponses.ReadJsonStatus(document.RootElement);
            if (checkStatus || status == "3") SankhyaResponses.EnsureSuccess(serviceName, status, message, tsErrorCode);
            return document;
        } catch
        {
            document.Dispose();
            throw;
        }
    }

    public async Task UploadAsync(
        string sessionKey,
        ReadOnlyMemory<byte> content,
        string fileName,
        bool asFileItem,
        string sessionId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        string path = $"sessionUpload.mge?sessionkey={Uri.EscapeDataString(sessionKey)}" + (asFileItem ? "&fitem=S&salvar=S&useCache=N" : "");

        // O servidor lê o nome do arquivo em ISO-8859-1 (em UTF-8, "olá.txt" vira "olÃ¡.txt").
        using HttpContent form = SankhyaMultipart.Create(Array.Empty<KeyValuePair<string, string>>(), "arquivo", fileName, content);

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("Cookie", $"JSESSIONID={sessionId}");

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, timeout.Token);
            EnsureHttpSuccess(response, "sessionUpload.mge");
        } catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SankhyaTransportException("Tempo esgotado ao enviar o arquivo para a sessão do Sankhya.", SankhyaErrorKind.Timeout, "sessionUpload.mge", ex);
        } catch (HttpRequestException ex)
        {
            throw new SankhyaTransportException(ex.Message, SankhyaErrorKind.Unavailable, "sessionUpload.mge", ex, ex.StatusCode);
        }
    }

    public async Task<string> SendPageAsync(string relativePath, HttpContent? content, string sessionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        using var request = new HttpRequestMessage(content == null ? HttpMethod.Get : HttpMethod.Post, relativePath) { Content = content };
        request.Headers.Add("Cookie", $"JSESSIONID={sessionId}");
        string page = relativePath.Split('?')[0];

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request, timeout.Token);
            EnsureHttpSuccess(response, page);
            return await response.Content.ReadAsStringAsync(timeout.Token);
        } catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SankhyaTransportException($"Tempo esgotado em {page}.", SankhyaErrorKind.Timeout, page, ex);
        } catch (HttpRequestException ex)
        {
            throw new SankhyaTransportException(ex.Message, SankhyaErrorKind.Unavailable, page, ex, ex.StatusCode);
        }
    }

    public async Task<Stream> DownloadAsync(string relativePath, string sessionId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, relativePath);
        request.Headers.Add("Cookie", $"JSESSIONID={sessionId}");

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        try
        {
            return await DownloadCoreAsync(request, relativePath, timeout.Token);
        } catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SankhyaTransportException("Tempo esgotado ao baixar o arquivo do Sankhya.", SankhyaErrorKind.Timeout, relativePath, ex);
        } catch (HttpRequestException ex)
        {
            throw new SankhyaTransportException(ex.Message, SankhyaErrorKind.Unavailable, relativePath, ex, ex.StatusCode);
        }
    }

    private async Task<Stream> DownloadCoreAsync(HttpRequestMessage request, string relativePath, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new SankhyaTransportException(
                $"Falha HTTP ao baixar o arquivo do Sankhya: {(int)response.StatusCode} {response.ReasonPhrase}",
                SankhyaErrorKind.Unavailable,
                relativePath,
                null,
                response.StatusCode);

        var buffer = new MemoryStream();
        await response.Content.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        return buffer;
    }

    private async Task<TResult> SendAsync<TResult>(
        string serviceName,
        Func<HttpContent> content,
        string path,
        string? sessionId,
        bool idempotent,
        Func<HttpContent, CancellationToken, Task<TResult>> read,
        CancellationToken cancellationToken)
    {
        int maxAttempts = idempotent ? _options.MaxRetries + 1 : 1;

        for (int attempt = 1;; attempt++)
        {
            using Activity? activity = SankhyaTelemetry.ActivitySource.StartActivity(serviceName, ActivityKind.Client);
            activity?.SetTag("sankhya.service", serviceName);
            var tags = new KeyValuePair<string, object?>("sankhya.service", serviceName);
            long start = Stopwatch.GetTimestamp();

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content() };
                if (sessionId != null) request.Headers.Add("Cookie", $"JSESSIONID={sessionId}");

                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(_options.Timeout);

                using HttpResponseMessage response = await _http.SendAsync(request, timeout.Token);
                EnsureHttpSuccess(response, serviceName);
                TResult result = await read(response.Content, timeout.Token);

                SankhyaTelemetry.Calls.Add(1, tags);
                Log.Called(_logger, serviceName, (int)response.StatusCode, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                return result;
            } catch (Exception ex) when (attempt < maxAttempts && IsTransient(ex))
            {
                SankhyaTelemetry.Errors.Add(1, tags, new KeyValuePair<string, object?>("sankhya.status", "transport"));
                Log.TransientRetry(_logger, serviceName, attempt, maxAttempts, ex);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1)), cancellationToken);
            } catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "timeout");
                SankhyaTelemetry.Errors.Add(1, tags, new KeyValuePair<string, object?>("sankhya.status", "timeout"));
                throw new SankhyaTransportException($"Tempo esgotado na chamada ao Sankhya ({serviceName}).", SankhyaErrorKind.Timeout, serviceName, ex);
            } catch (HttpRequestException ex)
            {
                activity?.SetStatus(ActivityStatusCode.Error, "unavailable");
                SankhyaTelemetry.Errors.Add(1, tags, new KeyValuePair<string, object?>("sankhya.status", "transport"));
                throw new SankhyaTransportException(ex.Message, SankhyaErrorKind.Unavailable, serviceName, ex, ex.StatusCode);
            } catch (System.Text.Json.JsonException ex)
            {
                throw new SankhyaTransportException("A resposta do Sankhya não pôde ser lida.", SankhyaErrorKind.Unavailable, serviceName, ex);
            } finally
            {
                SankhyaTelemetry.Duration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds, tags);
            }
        }
    }

    /// <remarks>
    /// Tempo esgotado, do cliente ou de um proxy (HTTP 504), não é transitório: a requisição pode continuar rodando no
    /// servidor, que recusa a mesma requisição repetida na sessão enquanto a primeira roda (no login, cada repetição
    /// pode deixar uma sessão órfã) (#53).
    /// </remarks>
    private static bool IsTransient(Exception ex) =>
        ex switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.GatewayTimeout } => false,
            HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } => true,
            _ => false
        };

    private static void EnsureHttpSuccess(HttpResponseMessage response, string what)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"Falha HTTP na chamada ao Sankhya ({what}): {(int)response.StatusCode} {response.ReasonPhrase}",
                null,
                response.StatusCode);
    }

    private static async Task<XDocument> ReadXmlAsync(HttpContent content, CancellationToken ct)
    {
        await using Stream stream = await content.ReadAsStreamAsync(ct);
        try
        {
            // A declaração XML diz a codificação (o Sankhya usa ISO-8859-1 ou UTF-8, conforme o serviço).
            return await XDocument.LoadAsync(stream, LoadOptions.None, ct);
        } catch (XmlException ex)
        {
            throw new HttpRequestException("A resposta do Sankhya veio sem conteúdo ou não pôde ser lida.", ex);
        }
    }

    private static byte[] Serialize(XElement envelope)
    {
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, WriterSettings))
            envelope.WriteTo(writer);
        return buffer.ToArray();
    }

    private static byte[] SerializeJson(string serviceName, Action<Utf8JsonWriter> writeRequestBody)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("serviceName", serviceName);
            writer.WritePropertyName("requestBody");
            writer.WriteStartObject();
            writeRequestBody(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }
}

internal static class SankhyaResponses
{
    private const string StatusSucesso = "1";

    /// <summary>Sucesso com mensagem (por exemplo, <c>setMensagemRetorno</c> num botão de ação Java).</summary>
    private const string StatusSucessoComMensagem = "2";

    /// <summary>
    /// <c>status</c>, <c>statusMessage</c> (texto puro no JSON; base64 só em respostas antigas) e
    /// <c>tsError.tsErrorCode</c> de uma resposta JSON.
    /// </summary>
    public static (string? Status, string? Message, string? TsErrorCode) ReadJsonStatus(JsonElement root)
    {
        string? status = root.TryGetProperty("status", out JsonElement s) ? s.ToString() : null;
        string? message = root.TryGetProperty("statusMessage", out JsonElement m) && m.ValueKind == JsonValueKind.String
                              ? SankhyaText.DecodeBase64(m.GetString())
                              : null;
        string? code = root.TryGetProperty("tsError", out JsonElement e) && e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("tsErrorCode", out JsonElement c)
                           ? c.ToString()
                           : null;
        return (status, message, code);
    }

    /// <summary>
    /// Decide pelo <c>status</c> (1 = sucesso; 2 = sucesso com mensagem); a mensagem só compõe o texto. Sem
    /// <c>status</c>, vale a presença de mensagem. O erro é classificado por <see cref="SankhyaErrorClassifier"/>.
    /// </summary>
    public static void EnsureSuccess(string serviceName, string? status, string? message, string? tsErrorCode)
    {
        bool falhou = string.IsNullOrEmpty(status) ? message != null : status is not (StatusSucesso or StatusSucessoComMensagem);
        if (!falhou) return;

        SankhyaException erro = SankhyaErrorClassifier.Create(serviceName, status, message, tsErrorCode);
        SankhyaTelemetry.Errors.Add(
            1,
            new KeyValuePair<string, object?>("sankhya.service", serviceName),
            new KeyValuePair<string, object?>("sankhya.status", status),
            new KeyValuePair<string, object?>("sankhya.error_kind", erro.Kind.ToString()));
        throw erro;
    }
}
