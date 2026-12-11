using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Attachments;

/// <summary>
/// Onde o Sankhya guarda os anexos de uma tela.
/// </summary>
public enum SankhyaAttachmentStore
{
    /// <summary>
    /// Aba "Anexos" (tabela <c>TSIATA</c>, entidade <c>Anexo</c>): Central de Notas, Portais de Vendas/Compras e Ordem de
    /// Serviço. O arquivo fica no banco.
    /// </summary>
    Record,

    /// <summary>
    /// "Anexos do Sistema", o clipe das telas (tabela <c>TSIANX</c>, entidade <c>AnexoSistema</c>): Financeiro, Contratos,
    /// Item da Nota, telas adicionais e as demais. O arquivo fica no repositório do servidor.
    /// </summary>
    System
}

/// <summary>
/// Registro que recebe anexos. Use as fábricas: <see cref="Note"/> e <see cref="ServiceOrder"/> (aba Anexos),
/// <see cref="Entity"/> (clipe de qualquer tela) e os atalhos <see cref="Financial"/>, <see cref="NoteItem"/>,
/// <see cref="Contract"/>.
/// </summary>
public sealed record SankhyaAttachmentTarget
{
    private SankhyaAttachmentTarget(SankhyaAttachmentStore store, string name, IReadOnlyList<string> key, int sequence)
    {
        Store = store;
        Name = name;
        Key = key;
        Sequence = sequence;
    }

    public SankhyaAttachmentStore Store { get; }

    /// <summary>
    /// <see cref="SankhyaAttachmentStore.Record"/>: o <c>TIPO</c> da <c>TSIATA</c> (<c>N</c> nota, <c>W</c> OS).
    /// <see cref="SankhyaAttachmentStore.System"/>: a entidade da tela (<c>NOMEINSTANCIA</c>, por exemplo <c>Financeiro</c>).
    /// </summary>
    public string Name { get; }

    /// <summary>Valores da chave do registro, na ordem da entidade.</summary>
    public IReadOnlyList<string> Key { get; }

    /// <summary>Só na aba Anexos: <c>SEQUENCIA</c> da <c>TSIATA</c> (0 nas telas conhecidas).</summary>
    public int Sequence { get; }

    /// <summary>Chave do registro como a tela grava: <c>CODATA</c> na aba Anexos, <c>PKREGISTRO</c> no clipe
    /// (<c>1958588_4_ItemNota</c>).</summary>
    public string RecordKey => Store == SankhyaAttachmentStore.Record ? Key[0] : string.Join("_", Key) + "_" + Name;

    internal string KeyWithoutEntity => string.Join("_", Key);

    /// <summary>Nota ou pedido da Central de Notas e dos Portais (aba Anexos, <c>TIPO N</c>, <c>CODATA = NUNOTA</c>).</summary>
    public static SankhyaAttachmentTarget Note(long noteNumber) => Record("N", noteNumber);

    /// <summary>Ordem de Serviço (aba Anexos, <c>TIPO W</c>, <c>CODATA = NUMOS</c>).</summary>
    public static SankhyaAttachmentTarget ServiceOrder(long serviceOrderNumber) => Record("W", serviceOrderNumber);

    /// <summary>Outra tela da aba Anexos, pelo <c>TIPO</c> da <c>TSIATA</c> e o código do registro (<c>CODATA</c>).</summary>
    public static SankhyaAttachmentTarget Record(string type, long code, int sequence = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return new SankhyaAttachmentTarget(SankhyaAttachmentStore.Record, type, new[] { code.ToString(CultureInfo.InvariantCulture) }, sequence);
    }

    /// <summary>
    /// Clipe ("Anexos do Sistema") de qualquer tela: a entidade (<c>Financeiro</c>, <c>Contrato</c>, <c>ItemNota</c>,
    /// <c>AD_MINHATELA</c>...) e os valores da chave do registro, na ordem da entidade.
    /// </summary>
    public static SankhyaAttachmentTarget Entity(string entityName, params object[] key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        if (key.Length == 0) throw new ArgumentException("Informe a chave do registro.", nameof(key));
        return new SankhyaAttachmentTarget(SankhyaAttachmentStore.System, entityName, key.Select(SankhyaValues.Format).ToArray(), 0);
    }

    /// <summary>Título do Financeiro (<c>NUFIN</c>), pelo clipe.</summary>
    public static SankhyaAttachmentTarget Financial(long financialNumber) => Entity("Financeiro", financialNumber);

    /// <summary>Item da nota (<c>NUNOTA</c> e <c>SEQUENCIA</c>), pelo clipe.</summary>
    public static SankhyaAttachmentTarget NoteItem(long noteNumber, int sequence) => Entity("ItemNota", noteNumber, sequence);

    /// <summary>Contrato (<c>NUMCONTRATO</c>), pelo clipe.</summary>
    public static SankhyaAttachmentTarget Contract(long contractNumber) => Entity("Contrato", contractNumber);

    public bool Equals(SankhyaAttachmentTarget? other) =>
        other is not null && Store == other.Store && Name == other.Name && Sequence == other.Sequence && Key.SequenceEqual(other.Key);

    public override int GetHashCode() => HashCode.Combine(Store, Name, Sequence, RecordKey);

    public override string ToString() => Store == SankhyaAttachmentStore.Record ? $"TSIATA {Name}/{RecordKey}" : $"TSIANX {RecordKey}";
}

/// <summary>
/// Anexo de um registro.
/// </summary>
/// <param name="Description">Descrição. Na aba Anexos é a chave do anexo (única por registro, até 50 caracteres).</param>
/// <param name="FileName">Nome do arquivo (<c>null</c> num link).</param>
/// <param name="Link">URL, quando o anexo é um link.</param>
/// <param name="Id"><c>NUATTACH</c> no clipe; <c>null</c> na aba Anexos.</param>
public sealed record SankhyaAttachment(
    SankhyaAttachmentTarget Target,
    string Description,
    string? FileName,
    string? Link,
    long? Id,
    int? UserCode,
    DateTime? ChangedAt)
{
    /// <summary><c>CHAVEARQUIVO</c> do clipe (hash do arquivo no repositório do servidor).</summary>
    public string? FileKey { get; init; }

    /// <summary>Aba Anexos: <c>TIPOCONTEUDO</c> (<c>P</c> pdf, <c>I</c> imagem, <c>N</c> nenhum/outro).</summary>
    public string? ContentKind { get; init; }

    /// <summary>Tem arquivo para baixar (um link não tem).</summary>
    public bool HasContent { get; init; }
}

/// <summary>
/// Arquivo baixado de um anexo. O conteúdo já está em memória; descarte o stream.
/// </summary>
public sealed record SankhyaAttachmentFile(string? FileName, string? ContentType, Stream Content) : IDisposable, IAsyncDisposable
{
    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>
/// Anexos de registros, nos dois mecanismos do Sankhya: a aba Anexos da nota e da OS (<c>TSIATA</c>) e o clipe das
/// demais telas (<c>TSIANX</c>). O alvo (<see cref="SankhyaAttachmentTarget"/>) decide o caminho. O Sankhya não confere
/// se o registro existe: confira antes de anexar.
/// </summary>
public interface ISankhyaAttachments
{
    /// <summary>Anexos do registro.</summary>
    Task<IReadOnlyList<SankhyaAttachment>> ListAsync(SankhyaAttachmentTarget target, CancellationToken cancellationToken = default);

    /// <summary>
    /// Anexa um arquivo, como a tela. Na aba Anexos a descrição é obrigatória e única (sem ela, vai o nome do arquivo,
    /// cortado em 50); repetida, falha com <see cref="SankhyaErrorKind.DuplicateKey"/>. Acentos fora do ISO-8859-1 viram
    /// <c>?</c> no nome e na descrição.
    /// </summary>
    Task<SankhyaAttachment> AddFileAsync(
        SankhyaAttachmentTarget target,
        string fileName,
        ReadOnlyMemory<byte> content,
        string? description = null,
        CancellationToken cancellationToken = default);

    /// <summary>Anexa um link (URL) sem arquivo.</summary>
    Task<SankhyaAttachment> AddLinkAsync(SankhyaAttachmentTarget target, string url, string description, CancellationToken cancellationToken = default);

    /// <summary>Baixa o arquivo do anexo.</summary>
    Task<SankhyaAttachmentFile> DownloadAsync(SankhyaAttachment attachment, CancellationToken cancellationToken = default);

    /// <summary>Remove o anexo. Permanente.</summary>
    Task RemoveAsync(SankhyaAttachment attachment, CancellationToken cancellationToken = default);
}

internal sealed partial class SankhyaAttachments(ISankhyaTransport transport, ISankhyaSession session) : ISankhyaAttachments
{
    internal const string Load = "mge@Attach.load";
    internal const string Save = "mge@Attach.save";
    internal const string Remove = "mge@Attach.remove";
    internal const string LoadContent = "mge@AnexosSP.carregaAnexo";
    internal const string SystemSave = "mge@AnexoSistemaSP.salvar";
    internal const string SystemDownload = "mge@AnexoSistemaSP.baixar";
    internal const string SystemDelete = "mge@AnexoSistemaSP.excluir";
    internal const string UploadPage = "uploadAnexo.mge";

    /// <summary>Prefixo da chave do upload do clipe (<c>KEY_SESSION</c> do <c>snk.js</c>).</summary>
    internal const string SystemSessionKey = "ANEXO_SISTEMA";

    private const int MaxDescription = 50;

    private static readonly string[] SystemFields =
        ["NUATTACH", "DESCRICAO", "NOMEARQUIVO", "LINK", "CHAVEARQUIVO", "CODUSU", "DHALTER", "DHCAD", "PKREGISTRO", "NOMEINSTANCIA"];

    public Task<IReadOnlyList<SankhyaAttachment>> ListAsync(SankhyaAttachmentTarget target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        return session.ExecuteAsync((id, ct) => ListCoreAsync(target, id, ct), cancellationToken);
    }

    public Task<SankhyaAttachment> AddFileAsync(
        SankhyaAttachmentTarget target,
        string fileName,
        ReadOnlyMemory<byte> content,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (content.IsEmpty) throw new ArgumentException("O arquivo está vazio.", nameof(content));
        ISankhyaTransportExtras extras = Extras();

        if (target.Store == SankhyaAttachmentStore.Record)
        {
            string text = (string.IsNullOrWhiteSpace(description) ? fileName : description).Trim();
            if (text.Length > MaxDescription)
            {
                if (!string.IsNullOrWhiteSpace(description))
                    throw new ArgumentException($"A descrição tem até {MaxDescription} caracteres (é a chave do anexo).", nameof(description));
                text = text[..MaxDescription];
            }

            return session.ExecuteAsync(async (id, ct) =>
            {
                await RenewAsync(id, ct);
                // Dois passos na mesma sessão: "carregar" guarda o registro na sessão e "salvar" grava no último carregado.
                await extras.SendPageAsync(
                    $"{UploadPage}?acao=carregar&codata={target.Key[0]}&sequencia={target.Sequence.ToString(CultureInfo.InvariantCulture)}" +
                    $"&tipo={Uri.EscapeDataString(target.Name)}",
                    null, id, ct);
                using HttpContent form = SankhyaMultipart.Create(new[] { new KeyValuePair<string, string>("descricao", text) }, "conteudo", fileName, content);
                string page = await extras.SendPageAsync($"{UploadPage}?acao=salvar&isEdit=false", form, id, ct);
                ThrowIfPageError(page);
                return await FindAsync(target, a => a.Description == text, id, ct);
            }, cancellationToken);
        }

        return session.ExecuteAsync(async (id, ct) =>
        {
            await RenewAsync(id, ct);
            string key = $"{SystemSessionKey}_{target.Name}_{target.KeyWithoutEntity}";
            await extras.UploadAsync(key, content, fileName, asFileItem: true, id, ct);
            long attach = await SaveSystemAsync(target, key, fileName, null, description ?? "", id, ct);
            return await FindAsync(target, a => a.Id == attach, id, ct);
        }, cancellationToken);
    }

    public Task<SankhyaAttachment> AddLinkAsync(SankhyaAttachmentTarget target, string url, string description, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (target.Store == SankhyaAttachmentStore.Record && description.Trim().Length > MaxDescription)
            throw new ArgumentException($"A descrição tem até {MaxDescription} caracteres (é a chave do anexo).", nameof(description));

        return session.ExecuteAsync(async (id, ct) =>
        {
            if (target.Store == SankhyaAttachmentStore.Record)
            {
                string text = description.Trim();
                if ((await ListCoreAsync(target, id, ct)).Any(a => a.Description == text))
                    throw new SankhyaException($"Já existe um anexo com a descrição '{text}' em {target}.", serviceName: Save, kind: SankhyaErrorKind.DuplicateKey);
                using (await transport.SendJsonAsync(Save, w =>
                       {
                           w.WriteStartObject("anexo");
                           WriteRecordKey(w, target);
                           w.WriteString("descricao", text);
                           w.WriteString("link", url);
                           w.WriteString("ehInclusao", "S");
                           w.WriteString("ehArquivoRepositorio", "N");
                           w.WriteEndObject();
                       }, id, idempotent: false, ct)) { }

                return await FindAsync(target, a => a.Description == text, id, ct);
            }

            long attach = await SaveSystemAsync(target, "", "", url, description, id, ct);
            return await FindAsync(target, a => a.Id == attach, id, ct);
        }, cancellationToken);
    }

    public Task<SankhyaAttachmentFile> DownloadAsync(SankhyaAttachment attachment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (!attachment.HasContent) throw new InvalidOperationException("O anexo é um link: não há arquivo para baixar.");
        SankhyaAttachmentTarget target = attachment.Target;

        // Preparar e baixar precisam da mesma sessão.
        return session.ExecuteAsync(async (id, ct) =>
        {
            string service = target.Store == SankhyaAttachmentStore.Record ? LoadContent : SystemDownload;
            using JsonDocument document = await transport.SendJsonAsync(service, w =>
            {
                if (target.Store == SankhyaAttachmentStore.Record)
                {
                    w.WriteStartObject("attach");
                    w.WriteString("entityName", "Anexo");
                    w.WriteString("contentField", "CONTEUDO");
                    w.WriteString("nameField", "ARQUIVO");
                    w.WriteStartObject("pk");
                    WriteDollar(w, "CODATA", target.Key[0]);
                    WriteDollar(w, "TIPO", target.Name);
                    WriteDollar(w, "DESCRICAO", attachment.Description);
                    WriteDollar(w, "SEQUENCIA", target.Sequence.ToString(CultureInfo.InvariantCulture));
                    WriteDollar(w, "SEQUENCIAPR", "0");
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                else
                {
                    WriteSystemParams(w, "paramsDown", attachment);
                }
            }, id, idempotent: true, ct);

            string[] path = target.Store == SankhyaAttachmentStore.Record ? new[] { "responseBody", "chaveAnexo" } : new[] { "responseBody", "chave" };
            string key = SankhyaJson.TryGetPath(document.RootElement, out JsonElement node, path) ? SankhyaJson.Text(node, "valor") ?? "" : "";
            if (key.Length == 0) throw new SankhyaException("O Sankhya não devolveu a chave do arquivo do anexo.", "1", service);

            Stream content = await transport.DownloadAsync($"visualizadorArquivos.mge?chaveArquivo={Uri.EscapeDataString(key)}&download=S&hidemail=S", id, ct);
            return new SankhyaAttachmentFile(attachment.FileName, ContentTypeOf(attachment.FileName), content);
        }, cancellationToken);
    }

    public Task RemoveAsync(SankhyaAttachment attachment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        SankhyaAttachmentTarget target = attachment.Target;
        return session.ExecuteAsync(async (id, ct) =>
        {
            if (target.Store == SankhyaAttachmentStore.Record)
            {
                using JsonDocument _ = await transport.SendJsonAsync(Remove, w =>
                {
                    w.WriteStartObject("anexo");
                    WriteRecordKey(w, target);
                    w.WriteString("descricao", attachment.Description);
                    w.WriteEndObject();
                }, id, idempotent: false, ct);
            }
            else
            {
                if (attachment.Id is null) throw new ArgumentException("Anexo do clipe sem Id (NUATTACH).", nameof(attachment));
                using JsonDocument _ = await transport.SendJsonAsync(SystemDelete, w => WriteSystemParams(w, "paramsDelete", attachment), id, idempotent: false, ct);
            }

            return true;
        }, cancellationToken);
    }

    private async Task<IReadOnlyList<SankhyaAttachment>> ListCoreAsync(SankhyaAttachmentTarget target, string id, CancellationToken ct)
    {
        var list = new List<SankhyaAttachment>();
        if (target.Store == SankhyaAttachmentStore.Record)
        {
            using JsonDocument document = await transport.SendJsonAsync(Load, w =>
            {
                w.WriteStartObject("criteria");
                w.WriteString("codata", target.Key[0]);
                w.WriteString("sequencia", target.Sequence.ToString(CultureInfo.InvariantCulture));
                w.WriteString("tipoAnexo", target.Name);
                w.WriteEndObject();
            }, id, idempotent: true, ct);

            if (SankhyaJson.TryGetPath(document.RootElement, out JsonElement items, "responseBody", "anexos", "anexo"))
                foreach (JsonElement item in SankhyaJson.Items(items))
                {
                    string? link = Blank(SankhyaJson.Text(item, "LINK"));
                    bool hasContent = SankhyaJson.Text(item, "TEMCONTEUDO") == "S";
                    list.Add(new SankhyaAttachment(
                        target,
                        (SankhyaJson.Text(item, "DESCRICAO") ?? "").Trim(),
                        link == null || hasContent ? Blank(SankhyaJson.Text(item, "ARQUIVO")) : null,
                        link,
                        null,
                        (int?)SankhyaJson.Long(item, "CODUSU"),
                        ParseDate(SankhyaJson.Text(item, "DTALTER"))) { ContentKind = Blank(SankhyaJson.Text(item, "TIPOCONTEUDO")), HasContent = hasContent });
                }

            return list;
        }

        for (int page = 0;; page++)
        {
            int current = page;
            using JsonDocument document = await transport.SendJsonAsync(SankhyaServices.LoadRecords, w =>
            {
                w.WriteStartObject("dataSet");
                w.WriteString("rootEntity", "AnexoSistema");
                w.WriteString("includePresentationFields", "N");
                w.WriteString("offsetPage", current.ToString(CultureInfo.InvariantCulture));
                w.WriteStartObject("criteria");
                w.WriteStartObject("expression");
                w.WriteString("$", "this.PKREGISTRO = ? AND this.NOMEINSTANCIA = ?");
                w.WriteEndObject();
                w.WriteStartArray("parameter");
                foreach (string value in new[] { target.RecordKey, target.Name })
                {
                    w.WriteStartObject();
                    w.WriteString("$", value);
                    w.WriteString("type", "S");
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteStartObject("entity");
                w.WriteStartObject("fieldset");
                w.WriteString("list", string.Join(",", SystemFields));
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }, id, idempotent: true, ct);

            if (!SankhyaJson.TryGetPath(document.RootElement, out JsonElement entities, "responseBody", "entities")) break;
            var names = new List<string>();
            if (SankhyaJson.TryGetPath(entities, out JsonElement fields, "metadata", "fields", "field"))
                names.AddRange(SankhyaJson.Items(fields).Select(f => SankhyaJson.Text(f, "name") ?? ""));
            if (SankhyaJson.TryGetPath(entities, out JsonElement rows, "entity"))
                foreach (JsonElement row in SankhyaJson.Items(rows))
                {
                    var v = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < names.Count; i++) v[names[i]] = Blank(SankhyaJson.Text(row, "f" + i.ToString(CultureInfo.InvariantCulture)));
                    string? file = v.GetValueOrDefault("NOMEARQUIVO");
                    string? link = v.GetValueOrDefault("LINK");
                    list.Add(new SankhyaAttachment(
                        target,
                        v.GetValueOrDefault("DESCRICAO") ?? "",
                        file,
                        link,
                        long.TryParse(v.GetValueOrDefault("NUATTACH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : null,
                        int.TryParse(v.GetValueOrDefault("CODUSU"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int u) ? u : null,
                        ParseDate(v.GetValueOrDefault("DHALTER") ?? v.GetValueOrDefault("DHCAD"))) { FileKey = v.GetValueOrDefault("CHAVEARQUIVO"), HasContent = file != null });
                }

            if (SankhyaJson.Text(entities, "hasMoreResult") != "true") break;
        }

        return list;
    }

    private async Task<long> SaveSystemAsync(SankhyaAttachmentTarget target, string sessionKey, string fileName, string? link, string description, string id, CancellationToken ct)
    {
        bool file = link == null;
        using JsonDocument document = await transport.SendJsonAsync(SystemSave, w =>
        {
            w.WriteStartObject("params");
            w.WriteString("pkEntity", target.KeyWithoutEntity);
            w.WriteString("keySession", file ? sessionKey : "");
            w.WriteString("nameEntity", target.Name);
            w.WriteString("description", description);
            w.WriteString("keyAttach", "");
            w.WriteString("typeAcess", "ALL");
            w.WriteString("typeApres", "GLO");
            w.WriteString("nuAttach", "");
            w.WriteString("nameAttach", file ? fileName : "");
            w.WriteString("link", link ?? "");
            w.WriteNumber("fileSelect", file ? 1 : 0);
            w.WriteString("oldFile", "");
            w.WriteEndObject();
        }, id, idempotent: false, ct);

        return SankhyaJson.TryGetPath(document.RootElement, out JsonElement chave, "responseBody", "chave") && SankhyaJson.Long(chave, "valor") is { } n
                   ? n
                   : throw new SankhyaException("O Sankhya não devolveu o NUATTACH do anexo.", "1", SystemSave);
    }

    private async Task<SankhyaAttachment> FindAsync(SankhyaAttachmentTarget target, Func<SankhyaAttachment, bool> match, string id, CancellationToken ct) =>
        (await ListCoreAsync(target, id, ct)).FirstOrDefault(match)
     ?? throw new SankhyaException($"O anexo foi enviado, mas não apareceu na lista de {target}.", "1", target.Store == SankhyaAttachmentStore.Record ? Load : SystemSave);

    private async Task RenewAsync(string id, CancellationToken ct)
    {
        // As páginas .mge respondem 200 mesmo com a sessão morta: uma consulta antes renova a sessão expirada.
        using JsonDocument _ = await transport.SendJsonAsync(SankhyaServices.ExecuteQuery, w => w.WriteString("sql", "SELECT 1 AS VIVA"), id, idempotent: true, ct);
    }

    private ISankhyaTransportExtras Extras() =>
        transport as ISankhyaTransportExtras ?? throw new NotSupportedException("Anexar arquivo exige o transporte padrão do pacote.");

    private static void ThrowIfPageError(string page)
    {
        Match m = PageError().Match(page);
        if (!m.Success) return;
        string message = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        SankhyaErrorKind kind = message.Contains("Já existe", StringComparison.OrdinalIgnoreCase) ? SankhyaErrorKind.DuplicateKey : SankhyaErrorKind.InvalidValue;
        throw new SankhyaException(message, "0", UploadPage, kind: kind);
    }

    private static void WriteRecordKey(Utf8JsonWriter w, SankhyaAttachmentTarget target)
    {
        w.WriteString("codata", target.Key[0]);
        w.WriteString("sequencia", target.Sequence.ToString(CultureInfo.InvariantCulture));
        w.WriteString("tipo", target.Name);
    }

    private static void WriteSystemParams(Utf8JsonWriter w, string name, SankhyaAttachment a)
    {
        w.WriteStartObject(name);
        w.WriteString("nuAttach", a.Id?.ToString(CultureInfo.InvariantCulture) ?? "");
        w.WriteString("pkEntity", a.Target.KeyWithoutEntity);
        w.WriteString("nameEntity", a.Target.Name);
        w.WriteString("nameAttach", a.FileName ?? "");
        w.WriteString("keyAttach", a.FileKey ?? "");
        w.WriteEndObject();
    }

    private static void WriteDollar(Utf8JsonWriter w, string name, string value)
    {
        w.WriteStartObject(name);
        w.WriteString("$", value);
        w.WriteEndObject();
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text?.Trim(), ["dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "dd/MM/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
            ? d
            : null;

    private static string? ContentTypeOf(string? fileName) =>
        Path.GetExtension(fileName ?? "").ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".txt" => "text/plain",
            ".xml" => "application/xml",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => null
        };

    [GeneratedRegex("class=\"uploadAnexo-error\">([^<]*)<")]
    private static partial Regex PageError();
}
