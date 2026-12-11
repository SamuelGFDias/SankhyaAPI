using System.Globalization;
using System.Text.Json;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Datasets;

/// <summary>
/// Registro para <see cref="ISankhyaDatasets.SaveAsync"/>: valores por nome de campo e, na alteração, a chave.
/// </summary>
/// <param name="Values">Campo → valor. Só os campos informados são gravados.</param>
/// <param name="PrimaryKey">Chave do registro a alterar. Sem chave, o registro é criado.</param>
public sealed record SankhyaDatasetRecord(IReadOnlyDictionary<string, object?> Values, IReadOnlyDictionary<string, object?>? PrimaryKey = null);

/// <summary>
/// Pedido de <c>DatasetSP.save</c>, o mecanismo de gravação das telas. Use quando o CRUD genérico não grava a entidade
/// (por exemplo, o <c>CONFIG</c> de um componente de BI ou o arquivo de um Módulo Java).
/// </summary>
/// <param name="EntityName">Entidade (<c>Gadget</c>, <c>ArquivoModulo</c>...).</param>
/// <param name="DataSetId">Id do dataset da tela (<c>001</c>, <c>X01</c>...).</param>
/// <param name="Fields">Campos, na ordem: definem os índices dos valores e as colunas da resposta.</param>
public sealed record SankhyaDatasetSave(string EntityName, string DataSetId, IReadOnlyList<string> Fields, IReadOnlyList<SankhyaDatasetRecord> Records)
{
    /// <summary>Listener da tela (<c>crudListener</c>), quando a entidade exige (por exemplo, <c>GadgetCRUDListener</c>).</summary>
    public string? CrudListener { get; init; }

    /// <summary>Classe que processa o save (<c>workerClass</c>), quando a tela usa uma.</summary>
    public string? WorkerClass { get; init; }
}

/// <summary>
/// Gravação e exclusão pelo mecanismo de dataset das telas (<c>DatasetSP</c>) e upload de arquivo para a sessão
/// (<c>sessionUpload.mge</c>).
/// </summary>
public interface ISankhyaDatasets
{
    /// <summary>
    /// <c>DatasetSP.save</c>: cria ou altera. Devolve uma linha por registro, com os valores (em texto) na ordem de
    /// <see cref="SankhyaDatasetSave.Fields"/>, inclusive a chave gerada.
    /// </summary>
    Task<IReadOnlyList<IReadOnlyList<string?>>> SaveAsync(SankhyaDatasetSave request, CancellationToken cancellationToken = default);

    /// <summary><c>DatasetSP.removeRecord</c>: remove os registros pelas chaves. Permanente.</summary>
    Task RemoveAsync(string entityName, IEnumerable<IReadOnlyDictionary<string, object?>> primaryKeys, string? dataSetId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Guarda um arquivo na sessão (<c>sessionUpload.mge</c>); o próximo <c>DatasetSP.save</c> com o valor
    /// <c>$file.session.key{chave}</c> o grava no campo binário. Upload e save precisam da mesma sessão: abra uma sessão
    /// explícita (<c>client.Session.LoginAsync()</c>) antes. O arquivo fica na sessão até o próximo upload (o save não o
    /// consome) e a resposta não confirma nada: confira o resultado no banco.
    /// </summary>
    /// <param name="asFileItem">Guarda como <c>FileItem</c> (<c>fitem=S</c>), formato que alguns serviços exigem.</param>
    Task UploadToSessionAsync(string sessionKey, ReadOnlyMemory<byte> content, string fileName, bool asFileItem = false, CancellationToken cancellationToken = default);
}

internal sealed class SankhyaDatasets(ISankhyaTransport transport, ISankhyaSession session) : ISankhyaDatasets
{
    public Task<IReadOnlyList<IReadOnlyList<string?>>> SaveAsync(SankhyaDatasetSave request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.EntityName);
        var index = request.Fields.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i, StringComparer.OrdinalIgnoreCase);
        foreach (string field in request.Records.SelectMany(r => r.Values.Keys))
            if (!index.ContainsKey(field))
                throw new ArgumentException($"O campo '{field}' não está em Fields.", nameof(request));

        return session.ExecuteAsync<IReadOnlyList<IReadOnlyList<string?>>>(async (id, ct) =>
        {
            using JsonDocument document = await transport.SendJsonAsync(SankhyaServices.DatasetSave, w =>
            {
                w.WriteString("dataSetID", request.DataSetId);
                w.WriteString("entityName", request.EntityName);
                w.WriteBoolean("standAlone", false);
                w.WriteStartArray("fields");
                foreach (string field in request.Fields) w.WriteStringValue(field);
                w.WriteEndArray();
                w.WriteStartArray("records");
                foreach (SankhyaDatasetRecord record in request.Records)
                {
                    w.WriteStartObject();
                    if (record.PrimaryKey != null) WriteMap(w, "pk", record.PrimaryKey);
                    w.WriteStartObject("values");
                    foreach ((string field, object? value) in record.Values)
                        w.WriteString(index[field].ToString(CultureInfo.InvariantCulture), SankhyaValues.Format(value));
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                if (request.CrudListener != null) w.WriteString("crudListener", request.CrudListener);
                if (request.WorkerClass != null) w.WriteString("workerClass", request.WorkerClass);
                w.WriteString("ignoreListenerMethods", "");
            }, id, idempotent: false, ct);

            var rows = new List<IReadOnlyList<string?>>();
            if (SankhyaJson.TryGetPath(document.RootElement, out JsonElement result, "responseBody", "result") && result.ValueKind == JsonValueKind.Array)
                foreach (JsonElement row in result.EnumerateArray())
                    rows.Add(row.ValueKind == JsonValueKind.Array
                                 ? row.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? null : v.ToString()).ToList()
                                 : [row.ToString()]);
            return rows;
        }, cancellationToken);
    }

    public Task RemoveAsync(string entityName, IEnumerable<IReadOnlyDictionary<string, object?>> primaryKeys, string? dataSetId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        ArgumentNullException.ThrowIfNull(primaryKeys);
        List<IReadOnlyDictionary<string, object?>> keys = primaryKeys.ToList();
        if (keys.Count == 0) throw new ArgumentException("Informe ao menos uma chave.", nameof(primaryKeys));

        return session.ExecuteAsync(async (id, ct) =>
        {
            using JsonDocument _ = await transport.SendJsonAsync(SankhyaServices.DatasetRemove, w =>
            {
                if (dataSetId != null) w.WriteString("dataSetID", dataSetId);
                w.WriteString("entityName", entityName);
                w.WriteBoolean("standAlone", false);
                w.WriteStartArray("pks");
                foreach (IReadOnlyDictionary<string, object?> key in keys)
                {
                    w.WriteStartObject();
                    foreach ((string field, object? value) in key) w.WriteString(field, SankhyaValues.Format(value));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteString("ignoreListenerMethods", "");
            }, id, idempotent: false, ct);
            return true;
        }, cancellationToken);
    }

    public Task UploadToSessionAsync(string sessionKey, ReadOnlyMemory<byte> content, string fileName, bool asFileItem = false, CancellationToken cancellationToken = default)
    {
        if (transport is not ISankhyaTransportExtras extras)
            throw new NotSupportedException("O upload para a sessão exige o transporte padrão do pacote.");

        return session.ExecuteAsync(async (id, ct) =>
        {
            // O upload responde 200 mesmo com a sessão morta: uma consulta antes renova a sessão expirada.
            using (await transport.SendJsonAsync(SankhyaServices.ExecuteQuery, w => w.WriteString("sql", "SELECT 1 AS VIVA"), id, idempotent: true, ct)) { }
            await extras.UploadAsync(sessionKey, content, fileName, asFileItem, id, ct);
            return true;
        }, cancellationToken);
    }

    private static void WriteMap(Utf8JsonWriter w, string name, IReadOnlyDictionary<string, object?> map)
    {
        w.WriteStartObject(name);
        foreach ((string field, object? value) in map) w.WriteString(field, SankhyaValues.Format(value));
        w.WriteEndObject();
    }
}
