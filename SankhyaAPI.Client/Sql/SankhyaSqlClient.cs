using System.Globalization;
using System.Text.Json;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Mapping;

namespace SankhyaAPI.Client.Sql;

/// <summary>
/// Consultas SQL pelo executeQuery. O SQL roda com o poder do usuário de integração e o servidor devolve no
/// máximo 5000 linhas.
/// </summary>
public interface ISankhyaSql
{
    /// <summary>
    /// Executa a consulta e mapeia cada linha para <typeparamref name="T"/> pelo nome da coluna
    /// (<c>[XmlElement]</c>/<c>[Key]</c> ou nome da propriedade).
    /// </summary>
    /// <exception cref="SankhyaTruncatedResultException">O resultado passou de 5000 linhas e foi cortado pelo servidor.</exception>
    Task<List<T>> QueryRawAsync<T>(SankhyaSql sql, CancellationToken cancellationToken = default) where T : class, new();

    /// <summary>
    /// Executa a consulta e devolve cada linha como dicionário coluna → valor .NET (<c>long</c>, <c>decimal</c>,
    /// <c>string</c> sem espaços nas pontas, <c>DateTime</c>, <c>bool</c> ou <c>null</c>).
    /// </summary>
    Task<List<Dictionary<string, object?>>> QueryAsDictionaryAsync(SankhyaSql sql, CancellationToken cancellationToken = default);

    /// <summary>
    /// Até <paramref name="maxRows"/> linhas (no máximo 4999), sem erro quando há mais: <see cref="SankhyaRows{T}.HasMore"/>
    /// diz se ficaram linhas de fora.
    /// </summary>
    Task<SankhyaRows<T>> QueryTopAsync<T>(SankhyaSql sql, int maxRows, CancellationToken cancellationToken = default) where T : class, new();

    /// <summary>
    /// Percorre um resultado de qualquer tamanho em páginas, embrulhando a consulta em
    /// <c>SELECT * FROM (sql) q ORDER BY ordenação OFFSET n ROWS FETCH NEXT tamanho ROWS ONLY</c>.
    /// </summary>
    /// <param name="orderBy">Ordenação estável (obrigatória), por exemplo <c>"CODPARC"</c>. Fixa no código, não do usuário.</param>
    /// <param name="pageSize">Linhas por chamada, até 5000.</param>
    /// <exception cref="ArgumentException">O SQL tem <c>ORDER BY</c> próprio (o SQL Server o recusa dentro da subconsulta): passe a ordenação em <paramref name="orderBy"/>.</exception>
    IAsyncEnumerable<T> QueryPagedAsync<T>(SankhyaSql sql, string orderBy, int pageSize = 1000, CancellationToken cancellationToken = default) where T : class, new();

    /// <summary>
    /// Consulta com parâmetros de verdade (<c>?</c> no SQL, um <see cref="SankhyaQueryParameter"/> por <c>?</c>, na ordem) pelo
    /// <c>ExecQuerySP.execQuery</c>, o serviço dos componentes de BI. Sem o teto de 5000 linhas do executeQuery. Cada linha
    /// vem como coluna → texto, no formato do serviço (decimal com a escala da coluna, data e hora
    /// <c>yyyy-MM-dd HH:mm:ss.f</c>, nulo como <c>null</c>). Só <c>SELECT</c>/<c>WITH</c>.
    /// </summary>
    /// <exception cref="ArgumentException">O SQL não começa com SELECT ou WITH.</exception>
    /// <exception cref="Exceptions.SankhyaException">Erro no SQL (o serviço responde status 1 com o erro no corpo; o pacote o converte).</exception>
    Task<List<Dictionary<string, string?>>> QueryWithParametersAsync(
        string sql,
        IEnumerable<SankhyaQueryParameter> parameters,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Esta implementação de ISankhyaSql não oferece consulta com parâmetros.");
}

/// <summary>
/// Parâmetro de <see cref="ISankhyaSql.QueryWithParametersAsync"/>. Tipos do serviço: <c>I</c> inteiro, <c>S</c> texto,
/// <c>D</c> data (<c>dd/MM/yyyy</c>), <c>IN</c> lista de inteiros (<c>1,2,3</c>).
/// </summary>
public sealed record SankhyaQueryParameter(string Type, string Value)
{
    public static SankhyaQueryParameter Integer(long value) => new("I", value.ToString(CultureInfo.InvariantCulture));

    public static SankhyaQueryParameter Text(string value) => new("S", value ?? throw new ArgumentNullException(nameof(value)));

    public static SankhyaQueryParameter Date(DateOnly value) => new("D", value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

    public static SankhyaQueryParameter Date(DateTime value) => new("D", value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

    public static SankhyaQueryParameter In(IEnumerable<long> values) =>
        new("IN", string.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture))));
}

/// <summary>
/// Linhas de uma consulta limitada e se ficaram outras de fora.
/// </summary>
public sealed record SankhyaRows<T>(IReadOnlyList<T> Items, bool HasMore);

internal sealed partial class SankhyaSqlClient(ISankhyaTransport transport, ISankhyaSession session, SqlDialect dialect) : ISankhyaSql
{
    private const int ServerRowLimit = 5000;

    public async Task<List<T>> QueryRawAsync<T>(SankhyaSql sql, CancellationToken cancellationToken = default)
        where T : class, new()
    {
        using JsonDocument document = await ExecuteAsync(sql.Render(dialect), null, cancellationToken);
        return Map<T>(document);
    }

    public async Task<SankhyaRows<T>> QueryTopAsync<T>(SankhyaSql sql, int maxRows, CancellationToken cancellationToken = default)
        where T : class, new()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxRows, ServerRowLimit - 1);

        // Com maxRows o servidor não marca burstLimit: pede uma linha a mais para saber se há outras
        // (por isso o máximo é 4999: com 5000 + 1 o teto do servidor esconderia a linha extra).
        using JsonDocument document = await ExecuteAsync(sql.Render(dialect), maxRows + 1, cancellationToken);
        List<T> rows = Map<T>(document);
        return new SankhyaRows<T>(rows.Take(maxRows).ToList(), rows.Count > maxRows);
    }

    public async IAsyncEnumerable<T> QueryPagedAsync<T>(
        SankhyaSql sql,
        string orderBy,
        int pageSize = 1000,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        where T : class, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderBy);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, ServerRowLimit);

        string inner = sql.Render(dialect);
        if (HasTopLevelOrderBy(inner))
            throw new ArgumentException(
                "O SQL da consulta paginada não pode ter ORDER BY próprio (o SQL Server o recusa dentro da subconsulta). Passe a ordenação em orderBy.",
                nameof(sql));

        for (long offset = 0;; offset += pageSize)
        {
            string page = $"SELECT * FROM ({inner}) q ORDER BY {orderBy} OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY";
            using JsonDocument document = await ExecuteAsync(page, null, cancellationToken);
            List<T> rows = Map<T>(document);
            foreach (T row in rows) yield return row;
            if (rows.Count < pageSize) yield break;
        }
    }

    /// <summary>
    /// <c>ORDER BY</c> fora de parênteses e de literais.
    /// </summary>
    internal static bool HasTopLevelOrderBy(string sql)
    {
        int depth = 0;
        bool quoted = false;
        for (int i = 0; i < sql.Length; i++)
        {
            char c = sql[i];
            if (c == '\'') quoted = !quoted;
            if (quoted) continue;
            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (depth == 0 && (i == 0 || !(char.IsLetterOrDigit(sql[i - 1]) || sql[i - 1] == '_')) && OrderByAt().IsMatch(sql.AsSpan(i))) return true;
        }

        return false;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^ORDER\s+BY\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex OrderByAt();

    internal static List<T> Map<T>(JsonDocument document)
        where T : class, new()
    {
        (List<(string Name, int Index)> columns, JsonElement rows) = Read(document);

        EntityMap map = SankhyaMaps.ForRow(typeof(T));
        var byName = columns.ToDictionary(c => c.Name, c => c.Index, StringComparer.OrdinalIgnoreCase);
        List<(MemberMap Member, int[] Indexes)> targets = map.Members
            .Where(m => m.Read != null && m.Set != null && m.Read.Columns.All(byName.ContainsKey))
            .Select(m => (m, m.Read!.Columns.Select(c => byName[c]).ToArray()))
            .ToList();

        var result = new List<T>(rows.GetArrayLength());
        foreach (JsonElement row in rows.EnumerateArray())
        {
            var item = (T)map.Create();
            foreach ((MemberMap member, int[] indexes) in targets)
                member.Assign(item, member.Read!.Compose(indexes.Select(i => (string?)AsText(row[i])).ToArray()));
            result.Add(item);
        }

        return result;
    }

    public async Task<List<Dictionary<string, object?>>> QueryAsDictionaryAsync(SankhyaSql sql, CancellationToken cancellationToken = default)
    {
        using JsonDocument document = await ExecuteAsync(sql.Render(dialect), null, cancellationToken);
        (List<(string Name, int Index)> columns, JsonElement rows) = Read(document);

        return rows.EnumerateArray()
                   .Select(row => columns.ToDictionary(c => c.Name, c => AsClr(row[c.Index])))
                   .ToList();
    }

    public Task<List<Dictionary<string, string?>>> QueryWithParametersAsync(
        string sql,
        IEnumerable<SankhyaQueryParameter> parameters,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        string start = sql.TrimStart().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries)[0];
        if (!start.Equals("SELECT", StringComparison.OrdinalIgnoreCase) && !start.Equals("WITH", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A consulta com parâmetros aceita só SELECT ou WITH.", nameof(sql));

        var body = new System.Xml.Linq.XElement("querydata",
            new System.Xml.Linq.XAttribute("query", sql),
            new System.Xml.Linq.XElement("config", new System.Xml.Linq.XAttribute("name", "maxRows"), new System.Xml.Linq.XAttribute("value", "-1")),
            parameters.Select(p => new System.Xml.Linq.XElement("param", new System.Xml.Linq.XAttribute("type", p.Type), new System.Xml.Linq.XAttribute("value", p.Value))));

        return session.ExecuteAsync(async (id, ct) =>
        {
            SankhyaXmlResponse response = await transport.SendXmlAsync(SankhyaServices.ExecQuery, [body], id, idempotent: true, ct);
            System.Xml.Linq.XElement? result = response.ResponseBody;
            // Erro de SQL vem com status 1 e o texto em queryExecResult/@ERRO.
            string? error = result?.Element("queryExecResult")?.Attribute("ERRO")?.Value;
            if (!string.IsNullOrEmpty(error))
                throw Exceptions.SankhyaErrorClassifier.Create(SankhyaServices.ExecQuery, "0", error, null);

            List<string> columns = result?.Element("metadata")?.Elements("column").Select(c => c.Attribute("name")?.Value ?? "").ToList() ?? [];
            return result?.Element("entity")?.Elements("line").Select(line =>
            {
                var values = line.Elements("column").ToDictionary(c => c.Attribute("name")?.Value ?? "", c => c.Attribute("value")?.Value, StringComparer.OrdinalIgnoreCase);
                return columns.ToDictionary(c => c, c => values.GetValueOrDefault(c), StringComparer.OrdinalIgnoreCase);
            }).ToList() ?? [];
        }, cancellationToken);
    }

    private Task<JsonDocument> ExecuteAsync(string sql, int? maxRows, CancellationToken cancellationToken) =>
        session.ExecuteAsync(
            (id, ct) => transport.SendJsonAsync(
                SankhyaServices.ExecuteQuery,
                w =>
                {
                    w.WriteString("sql", sql);
                    if (maxRows != null) w.WriteString("maxRows", maxRows.Value.ToString(CultureInfo.InvariantCulture));
                },
                id,
                idempotent: true,
                ct),
            cancellationToken);

    /// <summary>
    /// Nome e posição de cada coluna. A posição é <c>order - 1</c>, não a ordem em que o <c>fieldsMetadata</c> chega.
    /// </summary>
    private static (List<(string Name, int Index)> Columns, JsonElement Rows) Read(JsonDocument document)
    {
        if (!document.RootElement.TryGetProperty("responseBody", out JsonElement body) || body.ValueKind != JsonValueKind.Object)
            throw new SankhyaException("O executeQuery não devolveu o resultado. Confira o SQL.", "1", SankhyaServices.ExecuteQuery);

        if (body.TryGetProperty("burstLimit", out JsonElement burst) && burst.ValueKind == JsonValueKind.True)
            throw new SankhyaTruncatedResultException(
                $"O Sankhya cortou o resultado da consulta no limite de {ServerRowLimit} linhas do executeQuery. "
              + "Pagine a consulta (ORDER BY ... OFFSET ... FETCH NEXT ...) ou use o loadRecords.",
                SankhyaServices.ExecuteQuery);

        var columns = new List<(string Name, int Index)>();
        if (body.TryGetProperty("fieldsMetadata", out JsonElement metadata) && metadata.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement field in metadata.EnumerateArray())
                columns.Add((field.GetProperty("name").GetString() ?? "", field.GetProperty("order").GetInt32() - 1));
        }

        string? repeated = columns.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1)?.Key;
        if (repeated != null)
            throw new InvalidOperationException(
                $"A consulta devolveu a coluna '{repeated}' mais de uma vez. Dê um alias (AS) diferente a cada coluna.");

        JsonElement rows = body.TryGetProperty("rows", out JsonElement r) && r.ValueKind == JsonValueKind.Array
                               ? r
                               : JsonDocument.Parse("[]").RootElement;
        return (columns, rows);
    }

    private static string AsText(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Null or JsonValueKind.Undefined => "",
            JsonValueKind.True => "S",
            JsonValueKind.False => "N",
            _ => value.GetRawText()
        };

    private static object? AsClr(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => DateTime.TryParseExact(value.GetString(), "ddMMyyyy HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
                                        ? date
                                        : value.GetString()?.Trim(),
            JsonValueKind.Number => value.TryGetInt64(out long l) ? (object)l : value.GetDecimal(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
}
