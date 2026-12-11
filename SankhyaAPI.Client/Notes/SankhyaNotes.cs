using System.Globalization;
using System.Xml.Linq;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Sql;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Notes;

/// <summary>
/// Liberação de limite pendente (<c>TSILIB</c>) devolvida pela confirmação.
/// </summary>
/// <param name="Key">Chave do documento (<c>NUCHAVE</c>, o NUNOTA em <c>TGFCAB</c>).</param>
/// <param name="Event">Evento de liberação (por exemplo 18, "Confirmação de Nota").</param>
/// <param name="Liberator">Usuário liberador indicado (0 = qualquer um com permissão).</param>
public sealed record SankhyaPendingRelease(
    long Key,
    int Event,
    string? EventDescription,
    string Table,
    int Sequence,
    int CascadeSequence,
    int Liberator,
    decimal? CurrentValue,
    decimal? ReleasedValue);

/// <summary>
/// Resultado de <see cref="ISankhyaNotes.ConfirmAsync"/>.
/// </summary>
/// <param name="Confirmed"><c>STATUSNOTA = 'L'</c> depois da chamada. A resposta do servidor vem com status 1 mesmo quando a
/// confirmação ficou pendente de liberação.</param>
/// <param name="Warnings">Avisos do servidor (por exemplo "Liberação pendente para Confirmação.").</param>
/// <param name="PendingReleases">Liberações que travam a confirmação: decida com <see cref="ISankhyaNotes.DecideReleaseAsync"/>
/// (outro usuário) e confirme de novo.</param>
public sealed record SankhyaNoteConfirmation(long NoteNumber, bool Confirmed, IReadOnlyList<string> Warnings, IReadOnlyList<SankhyaPendingRelease> PendingReleases);

/// <summary>
/// Faturamento de pedidos (Portal de Vendas/Compras, <c>SelecaoDocumentoSP.faturar</c>).
/// </summary>
/// <param name="OperationType">TOP de destino (<c>CODTIPOPER</c>).</param>
/// <param name="Date">Data de faturamento.</param>
/// <param name="Series">Série da nota gerada (obrigatória quando a TOP de destino a exige, <c>CORE_E02247</c>).</param>
public sealed record SankhyaInvoiceRequest(int OperationType, DateOnly Date, string Series = "")
{
    /// <summary><c>FaturamentoNormal</c> (padrão) ou outro tipo aceito pela tela.</summary>
    public string Type { get; init; } = "FaturamentoNormal";

    /// <summary>Uma nota para cada pedido, em vez de juntar.</summary>
    public bool OneNotePerOrder { get; init; }

    /// <summary>Local de destino (transferência).</summary>
    public string? DestinationLocation { get; init; }

    /// <summary>Vencimento fixo das parcelas.</summary>
    public DateOnly? FixedDueDate { get; init; }
}

/// <summary>
/// Resultado do faturamento. A nota gerada nasce sem confirmar (<c>STATUSNOTA = 'A'</c>).
/// </summary>
/// <param name="Notes">NUNOTA das notas geradas.</param>
/// <param name="MovementType"><c>TIPMOV</c> da TOP de destino.</param>
/// <param name="Total">Valor faturado.</param>
public sealed record SankhyaInvoiceResult(IReadOnlyList<long> Notes, string? MovementType, decimal? Total);

/// <summary>
/// Decisão de uma liberação de limite (<c>LiberacaoLimitesSP.liberarNegarLimites</c>).
/// </summary>
/// <param name="Key"><c>NUCHAVE</c> (o NUNOTA).</param>
/// <param name="Event">Evento (<see cref="SankhyaPendingRelease.Event"/>).</param>
/// <param name="Approve"><c>true</c> libera; <c>false</c> nega.</param>
/// <param name="Value">Valor liberado.</param>
public sealed record SankhyaReleaseDecision(long Key, int Event, bool Approve, decimal Value)
{
    public string Observation { get; init; } = "";
    public string Table { get; init; } = "TGFCAB";
    public int Sequence { get; init; }
    public int CascadeSequence { get; init; }

    /// <summary>Usuário liberador. Padrão: o da sessão. O usuário 0 (SUP) é recusado (<c>CORE_E03927</c>).</summary>
    public int? UserCode { get; init; }
}

/// <summary>
/// Dados que a tela de baixa preenche para um título (<c>BaixaFinanceiroSP.montaDadosBaixa</c>): atributos de
/// <c>dadosBaixa</c> e de cada seção (<c>dadosAdicionais</c>, <c>dadosBancarios</c>, <c>impostos</c>, <c>valoresBaixa</c>,
/// <c>dadosPendencia</c>), como vieram.
/// </summary>
public sealed record SankhyaSettlementData(
    IReadOnlyDictionary<string, string> Attributes,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Sections);

/// <summary>
/// Notas e pedidos pelos serviços da Central de Notas (<c>CACSP</c>, módulo <c>mgecom</c>), com as regras da tela: TOP,
/// impostos, totais, numeração, estoque e financeiro. Valores dos campos: texto, número, <see cref="DateTime"/> ou
/// <see cref="DateOnly"/> (vão como <c>dd/MM/yyyy</c>). Nenhuma operação é repetida em falha de transporte.
/// </summary>
public interface ISankhyaNotes
{
    /// <summary>
    /// Inclui cabeçalho (<c>TGFCAB</c>) e itens (<c>TGFITE</c>) numa chamada (<c>CACSP.incluirNota</c>). Sem <c>TIPMOV</c>,
    /// lê o da TOP (o serviço exige); item sem <c>PERCDESC</c> vai com 0 (também exigido). Devolve o NUNOTA.
    /// </summary>
    /// <param name="informPrice"><c>true</c>: usa o <c>VLRUNIT</c> enviado; <c>false</c>: o servidor busca o preço.</param>
    Task<long> CreateAsync(
        IReadOnlyDictionary<string, object?> header,
        IEnumerable<IReadOnlyDictionary<string, object?>>? items = null,
        bool informPrice = true,
        CancellationToken cancellationToken = default);

    /// <summary>Altera campos do cabeçalho e recalcula a nota (<c>CACSP.incluirAlterarCabecalhoNota</c>).</summary>
    Task UpdateHeaderAsync(long noteNumber, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inclui (<paramref name="sequence"/> nulo) ou altera um item (<c>CACSP.incluirAlterarItemNota</c>). O serviço exige
    /// <c>PERCDESC</c>, <c>VLRDESC</c> e <c>VLRTOT</c>: faltando, vão 0, 0 e <c>QTDNEG × VLRUNIT − VLRDESC</c>. Devolve a SEQUENCIA.
    /// </summary>
    Task<int> SaveItemAsync(
        long noteNumber,
        IReadOnlyDictionary<string, object?> item,
        int? sequence = null,
        bool informPrice = true,
        CancellationToken cancellationToken = default);

    /// <summary>Exclui itens e recalcula a nota (<c>CACSP.excluirItemNota</c>).</summary>
    Task DeleteItemsAsync(long noteNumber, IEnumerable<int> sequences, CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirma (<c>CACSP.confirmarNota</c>). Confira <see cref="SankhyaNoteConfirmation.Confirmed"/>: com liberação de
    /// limite pendente, o servidor responde sucesso e a nota continua sem confirmar.
    /// </summary>
    Task<SankhyaNoteConfirmation> ConfirmAsync(long noteNumber, CancellationToken cancellationToken = default);

    /// <summary>Fatura pedidos confirmados numa TOP de destino (<c>SelecaoDocumentoSP.faturar</c>).</summary>
    Task<SankhyaInvoiceResult> InvoiceAsync(IEnumerable<long> orderNumbers, SankhyaInvoiceRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Exclui notas ou pedidos não confirmados (<c>CACSP.excluirNotas</c>): financeiro, liberações e vínculos vão junto, e o
    /// pedido de origem volta a pendente. Permanente.
    /// </summary>
    Task DeleteAsync(IEnumerable<long> noteNumbers, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela notas confirmadas (<c>CACSP.cancelarNota</c>): a nota sai da <c>TGFCAB</c> e vai para a <c>TGFCAN</c>. Com NF-e
    /// autorizada, o servidor também pede o cancelamento na SEFAZ. Devolve quantas foram canceladas.
    /// </summary>
    Task<int> CancelAsync(IEnumerable<long> noteNumbers, string justification, CancellationToken cancellationToken = default);

    /// <summary>Libera ou nega uma liberação pendente (tela Liberação de Limites). Depois, confirme a nota de novo.</summary>
    Task DecideReleaseAsync(SankhyaReleaseDecision decision, CancellationToken cancellationToken = default);

    /// <summary>Leitura: o que a tela de baixa preenche para o título (<c>NUFIN</c>) na data informada.</summary>
    Task<SankhyaSettlementData> GetSettlementDataAsync(long financialNumber, DateOnly settlementDate, CancellationToken cancellationToken = default);
}

internal sealed class SankhyaNotes(ISankhyaTransport transport, ISankhyaSession session, ISankhyaSql sql) : ISankhyaNotes
{
    public async Task<long> CreateAsync(
        IReadOnlyDictionary<string, object?> header,
        IEnumerable<IReadOnlyDictionary<string, object?>>? items = null,
        bool informPrice = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(header);
        var cab = new Dictionary<string, object?>(header, StringComparer.OrdinalIgnoreCase);
        cab.TryAdd("NUNOTA", null);

        if (cab.GetValueOrDefault("TIPMOV") is null or "" && cab.GetValueOrDefault("CODTIPOPER") is { } top)
        {
            // O serviço exige TIPMOV (CORE_E02670) e não o deduz da TOP.
            long codTop = Convert.ToInt64(top, CultureInfo.InvariantCulture);
            List<Dictionary<string, object?>> tops = await sql.QueryAsDictionaryAsync(
                $"SELECT TIPMOV FROM TGFTOP WHERE CODTIPOPER = {codTop} ORDER BY DHALTER DESC", cancellationToken);
            if (tops.Count > 0) cab["TIPMOV"] = tops[0]["TIPMOV"] as string;
        }

        var itens = new XElement("itens", new XAttribute("INFORMARPRECO", informPrice ? "True" : "False"));
        foreach (IReadOnlyDictionary<string, object?> item in items ?? [])
        {
            var i = new Dictionary<string, object?>(item, StringComparer.OrdinalIgnoreCase);
            i.TryAdd("NUNOTA", null);
            i.TryAdd("PERCDESC", 0); // exigido ("O campo 'Perc. desconto' deve ser informado")
            itens.Add(new XElement("item", Fields(i)));
        }

        XElement? body = await SendAsync(SankhyaServices.NoteCreate, new XElement("nota", new XElement("cabecalho", Fields(cab)), itens), cancellationToken);
        return ReadLong(body, "pk", "NUNOTA", SankhyaServices.NoteCreate);
    }

    public Task UpdateHeaderAsync(long noteNumber, IReadOnlyDictionary<string, object?> fields, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var cab = new Dictionary<string, object?>(fields, StringComparer.OrdinalIgnoreCase) { ["NUNOTA"] = noteNumber };
        return SendAsync(SankhyaServices.NoteHeaderSave, new XElement("nota", new XElement("cabecalho", Fields(cab))), cancellationToken);
    }

    public async Task<int> SaveItemAsync(
        long noteNumber,
        IReadOnlyDictionary<string, object?> item,
        int? sequence = null,
        bool informPrice = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var i = new Dictionary<string, object?>(item, StringComparer.OrdinalIgnoreCase) { ["NUNOTA"] = noteNumber, ["SEQUENCIA"] = sequence };
        // O serviço exige os três (CORE_E03235, CORE_E03236, CORE_E03238).
        i.TryAdd("PERCDESC", 0);
        i.TryAdd("VLRDESC", 0);
        if (!i.ContainsKey("VLRTOT") && i.GetValueOrDefault("QTDNEG") is { } qtd && i.GetValueOrDefault("VLRUNIT") is { } unit)
            i["VLRTOT"] = Decimal(qtd) * Decimal(unit) - Decimal(i["VLRDESC"] ?? 0);

        XElement? body = await SendAsync(
            SankhyaServices.NoteItemSave,
            new XElement("nota", new XAttribute("NUNOTA", noteNumber),
                new XElement("itens", new XAttribute("INFORMARPRECO", informPrice ? "True" : "False"), new XElement("item", Fields(i)))),
            cancellationToken);
        return (int)ReadLong(body, "pk", "SEQUENCIA", SankhyaServices.NoteItemSave);
    }

    public Task DeleteItemsAsync(long noteNumber, IEnumerable<int> sequences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sequences);
        var itens = new XElement("itens", sequences.Select(s => new XElement("item", new XElement("NUNOTA", noteNumber), new XElement("SEQUENCIA", s))));
        if (!itens.HasElements) throw new ArgumentException("Informe ao menos uma sequência.", nameof(sequences));
        return SendAsync(SankhyaServices.NoteItemDelete, new XElement("nota", new XAttribute("NUNOTA", noteNumber), itens), cancellationToken);
    }

    public async Task<SankhyaNoteConfirmation> ConfirmAsync(long noteNumber, CancellationToken cancellationToken = default)
    {
        XElement? body = await SendAsync(SankhyaServices.NoteConfirm, new XElement("nota", new XElement("NUNOTA", noteNumber)), cancellationToken);

        List<string> warnings = body?.Elements("avisos").Elements("aviso").Select(a => a.Value).ToList() ?? [];
        List<SankhyaPendingRelease> releases = body?.Elements("liberacoes").Elements("liberacao").Select(l => new SankhyaPendingRelease(
            (long?)Number(l.Attribute("chave")) ?? noteNumber,
            (int)(Number(l.Attribute("evento")) ?? 0),
            l.Attribute("descricaoEvento")?.Value,
            l.Attribute("tabela")?.Value ?? "TGFCAB",
            (int)(Number(l.Attribute("sequencia")) ?? 0),
            (int)(Number(l.Attribute("seqCascata")) ?? 0),
            (int)(Number(l.Attribute("liberador")) ?? 0),
            Number(l.Attribute("valorAtual")),
            Number(l.Attribute("valorLiberado")))).ToList() ?? [];

        List<Dictionary<string, object?>> status = await sql.QueryAsDictionaryAsync($"SELECT STATUSNOTA FROM TGFCAB WHERE NUNOTA = {noteNumber}", cancellationToken);
        bool confirmed = status.Count > 0 && status[0]["STATUSNOTA"] as string == "L";
        return new SankhyaNoteConfirmation(noteNumber, confirmed, warnings, releases);
    }

    public async Task<SankhyaInvoiceResult> InvoiceAsync(IEnumerable<long> orderNumbers, SankhyaInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(orderNumbers);
        ArgumentNullException.ThrowIfNull(request);
        var notas = new XElement("notas",
            new XAttribute("codTipOper", request.OperationType),
            new XAttribute("dtFaturamento", SankhyaValues.Format(request.Date)),
            new XAttribute("tipoFaturamento", request.Type),
            new XAttribute("dataValidada", "true"),
            new XAttribute("serie", request.Series),
            new XAttribute("codLocalDestino", request.DestinationLocation ?? ""),
            new XAttribute("conta2", "0"),
            new XAttribute("faturarTodosItens", "true"),
            new XAttribute("umaNotaParaCada", request.OneNotePerOrder ? "true" : "false"),
            new XAttribute("ehWizardFaturamento", "true"),
            new XAttribute("dtFixaVenc", request.FixedDueDate is { } due ? SankhyaValues.Format(due) : ""),
            new XAttribute("ehPedidoWeb", "false"),
            new XAttribute("nfeDevolucaoViaRecusa", "false"),
            new XElement("notasComMoeda"),
            orderNumbers.Select(n => new XElement("nota", n)));
        if (!notas.Elements("nota").Any()) throw new ArgumentException("Informe ao menos um pedido.", nameof(orderNumbers));

        XElement? body = await SendAsync(SankhyaServices.Invoice, notas, cancellationToken);
        XElement result = body?.Element("notas") ?? throw new SankhyaException("O faturamento não devolveu as notas geradas.", "1", SankhyaServices.NameOf(SankhyaServices.Invoice));
        return new SankhyaInvoiceResult(
            result.Elements("nota").Select(n => long.Parse(n.Value.Trim(), CultureInfo.InvariantCulture)).ToList(),
            result.Attribute("tipMov")?.Value,
            Number(result.Attribute("vlrNotaFat")));
    }

    public Task DeleteAsync(IEnumerable<long> noteNumbers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(noteNumbers);
        var notas = new XElement("notas", noteNumbers.Select(n => new XElement("nota", new XAttribute("NUNOTA", n))));
        if (!notas.HasElements) throw new ArgumentException("Informe ao menos uma nota.", nameof(noteNumbers));
        return SendAsync(SankhyaServices.NotesDelete, notas, cancellationToken);
    }

    public async Task<int> CancelAsync(IEnumerable<long> noteNumbers, string justification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(noteNumbers);
        ArgumentException.ThrowIfNullOrWhiteSpace(justification);
        var notas = new XElement("notasCanceladas",
            new XAttribute("justificativa", justification),
            new XAttribute("validarProcessosWmsEmAndamento", "true"),
            noteNumbers.Select(n => new XElement("nunota", n)));
        if (!notas.HasElements) throw new ArgumentException("Informe ao menos uma nota.", nameof(noteNumbers));

        XElement? body = await SendAsync(SankhyaServices.NoteCancel, notas, cancellationToken);
        return (int)(Number(body?.Element("resultadoCancelamento")?.Attribute("totalNotasCanceladas")) ?? 0);
    }

    public Task DecideReleaseAsync(SankhyaReleaseDecision decision, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var body = new XElement("params",
            new XAttribute("usuario", decision.UserCode?.ToString(CultureInfo.InvariantCulture) ?? ""),
            new XAttribute("liberar", decision.Approve ? "S" : "N"),
            new XAttribute("obsLib", decision.Observation),
            new XAttribute("vlrLib", decision.Value.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("confirmarNotaAutomaticamente", "N"),
            new XAttribute("compensarNotaAutomaticamente", "N"),
            new XElement("item",
                new XAttribute("nuChave", decision.Key),
                new XAttribute("tabela", decision.Table),
                new XAttribute("evento", decision.Event),
                new XAttribute("sequencia", decision.Sequence),
                new XAttribute("seqCascata", decision.CascadeSequence),
                new XAttribute("nucll", 0)));
        return SendAsync(SankhyaServices.ReleaseDecide, body, cancellationToken);
    }

    public async Task<SankhyaSettlementData> GetSettlementDataAsync(long financialNumber, DateOnly settlementDate, CancellationToken cancellationToken = default)
    {
        var body = new XElement("params",
            new XAttribute("nuFin", financialNumber),
            new XAttribute("novaDataBaixa", SankhyaValues.Format(settlementDate)),
            new XAttribute("reterImpostosRetroativos", "false"));
        XElement? response = await SendAsync(SankhyaServices.SettlementData, body, cancellationToken, idempotent: true);
        XElement data = response?.Element("dadosBaixa")
                     ?? throw new SankhyaException("O Sankhya não devolveu os dados da baixa.", "1", SankhyaServices.SettlementData);
        return new SankhyaSettlementData(
            Attributes(data),
            data.Elements().GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, string>)Attributes(g.First())));
    }

    private Task<XElement?> SendAsync(string serviceName, XElement body, CancellationToken cancellationToken, bool idempotent = false) =>
        session.ExecuteAsync(async (id, ct) => (await transport.SendXmlAsync(serviceName, [body], id, idempotent, ct)).ResponseBody, cancellationToken);

    private static IEnumerable<XElement> Fields(Dictionary<string, object?> fields) =>
        fields.Select(f => new XElement(f.Key.ToUpperInvariant(), SankhyaValues.Format(f.Value)));

    private static Dictionary<string, string> Attributes(XElement element) =>
        element.Attributes().ToDictionary(a => a.Name.LocalName, a => a.Value);

    private static long ReadLong(XElement? body, string parent, string name, string serviceName)
    {
        string? text = body?.Element(parent)?.Element(name)?.Value;
        return long.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
                   ? value
                   : throw new SankhyaException($"O Sankhya não devolveu {name} na resposta.", "1", SankhyaServices.NameOf(serviceName));
    }

    private static decimal? Number(XAttribute? attribute) =>
        decimal.TryParse(attribute?.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal value) ? value : null;

    private static decimal Decimal(object value) => Convert.ToDecimal(value is string s ? decimal.Parse(s, CultureInfo.InvariantCulture) : value, CultureInfo.InvariantCulture);
}
