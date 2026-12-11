using System.Globalization;
using System.Xml.Linq;
using System.Text.Json;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Sql;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Reports;

/// <summary>
/// Parâmetro de relatório.
/// </summary>
/// <param name="Name">Nome do parâmetro no relatório (atributo <c>nome</c>).</param>
/// <param name="Class">Classe Java do valor, por exemplo <c>java.lang.String</c>, <c>java.math.BigDecimal</c>, <c>java.sql.Timestamp</c>.</param>
/// <param name="Value">Valor já no formato esperado pelo relatório.</param>
public sealed record ReportParameter(string Name, string Class, string Value);

/// <summary>
/// Arquivo gerado por um relatório, já baixado. Descarte para liberar o conteúdo.
/// </summary>
public sealed class SankhyaReportFile(Stream content, string? contentType, string? format, bool canExport, bool canSendByEmail)
    : IAsyncDisposable, IDisposable
{
    public Stream Content { get; } = content;
    public string? ContentType { get; } = contentType;
    public string? Format { get; } = format;
    public bool CanExport { get; } = canExport;
    public bool CanSendByEmail { get; } = canSendByEmail;

    public ValueTask DisposeAsync() => Content.DisposeAsync();

    public void Dispose() => Content.Dispose();
}

/// <summary>Relatório formatado cadastrado (<c>TSIRFE</c>).</summary>
/// <param name="Code"><c>NURFE</c>.</param>
/// <param name="Format"><c>P</c> PDF, <c>X</c> XLS, <c>E</c> XLSX, <c>W</c> DOCX.</param>
/// <param name="InstanceName">Tela/instância em que o relatório aparece (<c>TDDINS.NOMEINSTANCIA</c>), quando ligado.</param>
public sealed record SankhyaReportInfo(int Code, string? Description, string? Category, string? Format, string? InstanceName);

/// <summary>Parâmetro que a tela pede antes de gerar o relatório.</summary>
/// <param name="Class">Classe Java (<c>java.lang.String</c>, <c>java.math.BigDecimal</c>, <c>java.sql.Timestamp</c>, <c>java.lang.Boolean</c>).</param>
/// <param name="Required"><c>false</c> só quando o parâmetro tem valor padrão. O servidor não confere: omitido chega nulo.</param>
/// <param name="LookupInstance">Entidade da pesquisa, quando o parâmetro tem pesquisa.</param>
public sealed record SankhyaReportParameterInfo(string Name, string? Description, string Class, bool Required, string? LookupInstance);

/// <summary>Relatório oferecido no menu de impressão de uma tela para o registro.</summary>
public sealed record SankhyaRecordReport(int Code, string? Label);

/// <summary>Chave do registro para relatório ligado a uma tela (<c>PK_&lt;CAMPO&gt;</c> no relatório).</summary>
/// <param name="Type"><c>I</c> número ou <c>S</c> texto.</param>
public sealed record ReportKeyParameter(string Field, string Type, string Value);

/// <summary>
/// Relatórios do Sankhya (VisualizadorRelatorios).
/// </summary>
public interface ISankhyaReports
{
    /// <summary>
    /// Relatórios formatados cadastrados (<c>TSIRFE</c>); <paramref name="term"/> filtra por descrição ou categoria.
    /// </summary>
    Task<IReadOnlyList<SankhyaReportInfo>> ListAsync(string? term = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Esta implementação de ISankhyaReports não lista relatórios.");

    /// <summary>
    /// Parâmetros que o relatório pede (<c>VisualizadorRelatorios.requisitarParametros</c>), de todos os arquivos, filhos
    /// inclusive. Também valida a estrutura do relatório (sub-relatório sem arquivo, dois principais).
    /// </summary>
    Task<IReadOnlyList<SankhyaReportParameterInfo>> GetParametersAsync(int reportCode, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Esta implementação de ISankhyaReports não lê parâmetros.");

    /// <summary>
    /// Relatórios que a tela oferece para o registro (<c>VisualizadorRelatorios.getRelatoriosDisponiveisPorInstancia</c>),
    /// já filtrados pela expressão "mostrar quando" de cada relatório.
    /// </summary>
    /// <param name="instanceName">Entidade da tela, por exemplo <c>Empresa</c>.</param>
    /// <param name="primaryKey">Chave do registro (campo → valor).</param>
    Task<IReadOnlyList<SankhyaRecordReport>> ListForRecordAsync(
        string instanceName,
        IReadOnlyDictionary<string, object?> primaryKey,
        string? resourceId = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Esta implementação de ISankhyaReports não lista relatórios por registro.");

    /// <summary>
    /// Gera o relatório ligado a uma tela para um ou mais registros (um bloco por registro, no mesmo arquivo).
    /// <paramref name="records"/>: a chave de cada registro (<c>PK_&lt;CAMPO&gt;</c>).
    /// </summary>
    /// <exception cref="SankhyaException"><see cref="SankhyaErrorKind.NotFound"/> quando o relatório não tem linhas.</exception>
    Task<SankhyaReportFile> GenerateForRecordsAsync(
        int reportCode,
        IEnumerable<IReadOnlyList<ReportKeyParameter>> records,
        IEnumerable<ReportParameter>? parameters = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Esta implementação de ISankhyaReports não gera relatório por registro.");

    /// <summary>
    /// Gera o relatório e baixa o arquivo na mesma sessão, numa chamada só.
    /// </summary>
    /// <param name="reportCode">Código do relatório (<c>NURFE</c>).</param>
    /// <exception cref="SankhyaException"><see cref="SankhyaErrorKind.NotFound"/> quando o relatório não tem linhas
    /// ("Nenhuma página a apresentar").</exception>
    Task<SankhyaReportFile> GenerateAsync(
        int reportCode,
        IEnumerable<ReportParameter> parameters,
        CancellationToken cancellationToken = default);
}

internal sealed class SankhyaReports(ISankhyaTransport transport, ISankhyaSession session, ISankhyaSql? sql = null) : ISankhyaReports
{
    public async Task<IReadOnlyList<SankhyaReportInfo>> ListAsync(string? term = null, CancellationToken cancellationToken = default)
    {
        if (sql == null) throw new NotSupportedException("Listar relatórios exige o cliente SQL.");
        string like = "%" + (term ?? "").Trim().ToUpperInvariant() + "%";
        List<Dictionary<string, object?>> rows = await sql.QueryAsDictionaryAsync(
            $"""
             SELECT R.NURFE, R.DESCRICAO, R.CATEGORIA, R.FORMATO, I.NOMEINSTANCIA
             FROM TSIRFE R LEFT JOIN TDDINS I ON I.NUINSTANCIA = R.NUINSTANCIA
             WHERE UPPER(R.DESCRICAO) LIKE {like} OR UPPER(COALESCE(R.CATEGORIA, '')) LIKE {like}
             ORDER BY R.NURFE
             """,
            cancellationToken);
        return rows.Select(r => new SankhyaReportInfo(
            Convert.ToInt32(r["NURFE"], CultureInfo.InvariantCulture),
            r["DESCRICAO"] as string,
            r["CATEGORIA"] as string,
            r["FORMATO"] as string,
            r["NOMEINSTANCIA"] as string)).ToList();
    }

    public Task<IReadOnlyList<SankhyaReportParameterInfo>> GetParametersAsync(int reportCode, CancellationToken cancellationToken = default) =>
        session.ExecuteAsync<IReadOnlyList<SankhyaReportParameterInfo>>(async (id, ct) =>
        {
            using JsonDocument document = await transport.SendJsonAsync(
                SankhyaServices.ReportParameters,
                w =>
                {
                    w.WriteStartObject("relatorio");
                    w.WriteNumber("nuRfe", reportCode);
                    w.WriteEndObject();
                },
                id,
                idempotent: true,
                ct);

            if (!SankhyaJson.TryGetPath(document.RootElement, out JsonElement list, "responseBody", "parametros", "parametro")) return [];
            return SankhyaJson.Items(list).Select(p => new SankhyaReportParameterInfo(
                SankhyaJson.Text(p, "nome") ?? "",
                SankhyaJson.Text(p, "descricao"),
                SankhyaJson.Text(p, "classe") ?? "java.lang.String",
                SankhyaJson.Text(p, "requerido") == "true",
                SankhyaJson.Text(p, "pesquisa") == "true" ? SankhyaJson.Text(p, "instancia") : null)).ToList();
        }, cancellationToken);

    public Task<IReadOnlyList<SankhyaRecordReport>> ListForRecordAsync(
        string instanceName,
        IReadOnlyDictionary<string, object?> primaryKey,
        string? resourceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceName);
        ArgumentNullException.ThrowIfNull(primaryKey);

        return session.ExecuteAsync<IReadOnlyList<SankhyaRecordReport>>(async (id, ct) =>
        {
            using JsonDocument document = await transport.SendJsonAsync(
                SankhyaServices.ReportsForInstance,
                w =>
                {
                    w.WriteStartObject("instancia");
                    w.WriteString("nome", instanceName);
                    w.WriteStartArray("pk");
                    foreach ((string field, object? value) in primaryKey)
                    {
                        w.WriteStartObject();
                        w.WriteString("name", field);
                        w.WriteString("$", SankhyaValues.Format(value));
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteString("resourceID", resourceId ?? "");
                    w.WriteEndObject();
                },
                id,
                idempotent: true,
                ct);

            if (!SankhyaJson.TryGetPath(document.RootElement, out JsonElement list, "responseBody", "relatorios", "relatorio")) return [];
            return SankhyaJson.Items(list)
                              .Select(r => new SankhyaRecordReport((int)(SankhyaJson.Long(r, "nuRfe") ?? 0), SankhyaJson.Text(r, "label")))
                              .ToList();
        }, cancellationToken);
    }

    public Task<SankhyaReportFile> GenerateForRecordsAsync(
        int reportCode,
        IEnumerable<IReadOnlyList<ReportKeyParameter>> records,
        IEnumerable<ReportParameter>? parameters = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        List<IReadOnlyList<ReportKeyParameter>> keys = records.ToList();
        if (keys.Count == 0) throw new ArgumentException("Informe ao menos um registro.", nameof(records));

        return GenerateCoreAsync(reportCode, parameters ?? [], body =>
        {
            // Verificado na homologação: <othersPks><pk nome tipo valor/></othersPks> por registro (com <pk><parametro/></pk>
            // o servidor responde "Erro interno (NPE)").
            body.Add(new XElement("parametrosPK", keys[0].Select(k => KeyElement("parametro", k))));
            body.Add(keys.Select(k => new XElement("othersPks", k.Select(key => KeyElement("pk", key)))));
        }, cancellationToken);

        static XElement KeyElement(string element, ReportKeyParameter k) =>
            new(element,
                new XAttribute("nome", k.Field.StartsWith("PK_", StringComparison.OrdinalIgnoreCase) ? k.Field : "PK_" + k.Field),
                new XAttribute("tipo", k.Type),
                new XAttribute("valor", k.Value));
    }

    public Task<SankhyaReportFile> GenerateAsync(
        int reportCode,
        IEnumerable<ReportParameter> parameters,
        CancellationToken cancellationToken = default) =>
        GenerateCoreAsync(reportCode, parameters, null, cancellationToken);

    private Task<SankhyaReportFile> GenerateCoreAsync(
        int reportCode,
        IEnumerable<ReportParameter> parameters,
        Action<XElement>? extend,
        CancellationToken cancellationToken)
    {
        var body = new XElement(
            "relatorio",
            new XAttribute("nuRfe", reportCode.ToString(CultureInfo.InvariantCulture)),
            new XElement(
                "parametros",
                parameters.Select(p => new XElement(
                    "parametro",
                    new XAttribute("nome", p.Name),
                    new XAttribute("classe", p.Class),
                    new XAttribute("valor", p.Value)))));
        extend?.Invoke(body);

        // Gerar e baixar precisam da mesma sessão: as duas chamadas ficam dentro de uma execução.
        return session.ExecuteAsync(async (id, ct) =>
        {
            SankhyaXmlResponse response = await transport.SendXmlAsync(SankhyaServices.Report, [body], id, idempotent: false, ct);
            XElement chave = response.ResponseBody?.Element("chave")
                          ?? throw new SankhyaException("O relatório não devolveu a chave do arquivo.", response.Status, SankhyaServices.Report);
            string key = chave.Attribute("valor")?.Value
                      ?? throw new SankhyaException("O relatório não devolveu a chave do arquivo.", response.Status, SankhyaServices.Report);

            Stream content = await transport.DownloadAsync(
                $"visualizadorArquivos.mge?chaveArquivo={Uri.EscapeDataString(key)}&download=S&hidemail=S",
                id,
                ct);

            return new SankhyaReportFile(
                content,
                chave.Attribute("contentType")?.Value,
                chave.Attribute("format")?.Value,
                chave.Attribute("permiteExportar")?.Value is "S" or "true",
                chave.Attribute("canSendViaEmail")?.Value is "S" or "true");
        }, cancellationToken);
    }
}
