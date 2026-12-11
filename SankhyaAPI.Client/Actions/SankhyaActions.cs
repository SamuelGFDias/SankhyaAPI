using System.Globalization;
using System.Text;
using System.Text.Json;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Actions;

/// <summary>
/// Botão de ação de uma entidade (<c>TSIBTA</c>), como o <c>ActionButtonsSP.getActions</c> devolve.
/// </summary>
/// <param name="Id">Código do botão (<c>IDBTNACAO</c>), usado em <see cref="ISankhyaActions.ExecuteJavaAsync"/>.</param>
/// <param name="Type"><c>RJ</c> (rotina Java), <c>SC</c> (script), <c>SP</c> (procedure), <c>LC</c>, <c>EB</c>.</param>
/// <param name="Description">Texto do botão.</param>
/// <param name="JavaClass">Classe Java chamada (só em <c>RJ</c>).</param>
/// <param name="ModuleCode">Módulo Java (<c>codModulo</c>) da classe (só em <c>RJ</c>).</param>
/// <param name="Parameters">Parâmetros que o botão pede (<c>promptParam</c>).</param>
/// <param name="Config">Configuração completa do botão (<c>actionConfig</c>), em JSON.</param>
public sealed record SankhyaActionButton(
    int Id,
    string? Type,
    string? Description,
    string? JavaClass,
    int? ModuleCode,
    IReadOnlyList<SankhyaActionPrompt> Parameters,
    string Config);

/// <summary>
/// Parâmetro que o botão pede (<c>promptParam</c>). O servidor não confere a declaração: entrega ao Java o que for enviado.
/// </summary>
/// <param name="Name">Nome (diferencia maiúsculas no <c>ctx.getParam</c>).</param>
/// <param name="Label">Rótulo mostrado na tela.</param>
/// <param name="Type">Tipo declarado (<c>S</c>, <c>I</c>, <c>D</c>, <c>DT</c>, <c>B</c>, <c>ENTITY</c>...).</param>
/// <param name="Required">Se a tela exige o valor.</param>
public sealed record SankhyaActionPrompt(string Name, string? Label, string? Type, bool Required);

/// <summary>
/// Parâmetro enviado ao botão. <see cref="Type"/>: <c>S</c> texto, <c>I</c> inteiro, <c>F</c> decimal, <c>D</c> data
/// (<c>dd/MM/yyyy [HH:mm:ss]</c>). Use as fábricas, que já formatam o valor.
/// </summary>
public sealed record SankhyaActionParameter(string Name, string Type, string? Value)
{
    public static SankhyaActionParameter Text(string name, string? value) => new(name, "S", value);

    public static SankhyaActionParameter Integer(string name, long value) => new(name, "I", value.ToString(CultureInfo.InvariantCulture));

    public static SankhyaActionParameter Decimal(string name, decimal value) => new(name, "F", value.ToString(CultureInfo.InvariantCulture));

    public static SankhyaActionParameter Date(string name, DateTime value) =>
        new(name, "D", value.TimeOfDay == TimeSpan.Zero
                           ? value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                           : value.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture));

    public static SankhyaActionParameter Date(string name, DateOnly value) =>
        new(name, "D", value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

    /// <summary>Booleano como <c>S</c>/<c>N</c> em texto (o Java recebe <c>String</c>).</summary>
    public static SankhyaActionParameter Flag(string name, bool value) => new(name, "S", value ? "S" : "N");
}

/// <summary>
/// O que enviar a um botão de ação Java.
/// </summary>
public sealed class SankhyaActionRequest
{
    /// <summary>Parâmetros (<c>ctx.getParam</c>).</summary>
    public List<SankhyaActionParameter> Parameters { get; } = [];

    /// <summary>
    /// Registros selecionados (<c>ctx.getLinhas()</c>), um dicionário campo → valor por registro. Com chave existente no
    /// banco, o Java lê o banco e ignora o resto: mande só a chave.
    /// </summary>
    public List<IReadOnlyDictionary<string, object?>> Rows { get; } = [];

    /// <summary>Registro mestre (<c>ctx.getLinhaPai()</c>).</summary>
    public IReadOnlyDictionary<string, object?>? Master { get; set; }

    /// <summary>Entidade do registro mestre.</summary>
    public string? MasterEntityName { get; set; }

    /// <summary>
    /// Respostas às confirmações que a rotina pede (<c>ctx.confirmar</c>/<c>confirmarSimNao</c>), por sequência: <c>true</c>
    /// = sim/ok. Sem resposta para uma sequência, a execução devolve <see cref="SankhyaActionResultKind.Confirmation"/>.
    /// </summary>
    public Dictionary<int, bool> Confirmations { get; } = [];

    /// <summary>O que a tela recarregaria (<c>NONE</c>, <c>SEL</c>, <c>ALL</c>, <c>PARENT</c>, <c>MASTER</c>). Sem efeito no servidor.</summary>
    public string RefreshType { get; set; } = "NONE";

    public SankhyaActionRequest With(SankhyaActionParameter parameter)
    {
        Parameters.Add(parameter);
        return this;
    }

    public SankhyaActionRequest WithRow(IReadOnlyDictionary<string, object?> row)
    {
        Rows.Add(row);
        return this;
    }
}

public enum SankhyaActionResultKind
{
    /// <summary>A rotina terminou sem mensagem (<c>status 1</c>).</summary>
    Completed,

    /// <summary>A rotina terminou com <c>setMensagemRetorno</c> (<c>status 2</c>, que é sucesso).</summary>
    Message,

    /// <summary>A rotina falhou: <c>mostraErro</c> ou exceção (<c>status 0</c>).</summary>
    Error,

    /// <summary>A rotina pediu confirmação sem resposta em <see cref="SankhyaActionRequest.Confirmations"/>; nada depois dela rodou.</summary>
    Confirmation
}

/// <summary>
/// Pedido de confirmação de uma rotina Java.
/// </summary>
/// <param name="Sequence">Sequência a responder em <see cref="SankhyaActionRequest.Confirmations"/>.</param>
/// <param name="YesNo"><c>confirmarSimNao</c> (sim/não) em vez de <c>confirmar</c> (ok/cancelar).</param>
public sealed record SankhyaActionConfirmation(int Sequence, string? Title, string? Message, bool YesNo);

/// <summary>
/// Resultado de um botão de ação Java. Erro da rotina não lança exceção: vem em <see cref="Kind"/> = <see cref="SankhyaActionResultKind.Error"/>.
/// </summary>
/// <param name="Message">Texto como a rotina mandou (pode ter HTML; mostre como texto). No erro de <c>mostraErro</c>, sem o prefixo "Regra Personalizada".</param>
/// <param name="IsCustomRule">O erro veio de <c>mostraErro</c> ou de exceção da rotina.</param>
/// <param name="TsErrorCode">Código do erro, quando há (<c>CORE_E01128</c> no <c>mostraErro</c>).</param>
/// <param name="Routine">Classe que falhou, quando o servidor informa.</param>
public sealed record SankhyaActionResult(
    SankhyaActionResultKind Kind,
    string Status,
    string? Message,
    bool IsCustomRule,
    string? TsErrorCode,
    string? Routine,
    SankhyaActionConfirmation? Confirmation)
{
    /// <summary>Terminou bem (com ou sem mensagem).</summary>
    public bool Succeeded => Kind is SankhyaActionResultKind.Completed or SankhyaActionResultKind.Message;
}

/// <summary>
/// Botões de ação (<c>ActionButtonsSP</c>): listar os de uma entidade e executar uma rotina Java.
/// </summary>
public interface ISankhyaActions
{
    /// <summary>
    /// Botões da entidade (<c>TSIBTA.NOMEINSTANCIA</c>, por exemplo <c>CabecalhoNota</c>), respeitando o acesso do usuário.
    /// </summary>
    /// <param name="resourceId">Tela, para o filtro por <c>RESOURCEID</c>. Padrão: o nome da entidade.</param>
    Task<IReadOnlyList<SankhyaActionButton>> ListAsync(string entityName, string? resourceId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executa o botão de ação Java (tipo <c>RJ</c>) pelo código, como o clique na tela. Classe e módulo vêm do botão no
    /// banco. <b>Efeito real:</b> o que a rotina grava, grava. Nunca é repetido em falha de transporte.
    /// </summary>
    Task<SankhyaActionResult> ExecuteJavaAsync(int actionId, SankhyaActionRequest? request = null, CancellationToken cancellationToken = default);
}

internal sealed class SankhyaActions(ISankhyaTransport transport, ISankhyaSession session) : ISankhyaActions
{
    private const string CustomRulePrefix = "<b>Regra Personalizada:</b><br>";
    private const string ConfirmEvent = "br.com.sankhya.actionbutton.clientconfirm";
    private const int MaxConfirmationRounds = 10;

    public Task<IReadOnlyList<SankhyaActionButton>> ListAsync(string entityName, string? resourceId = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityName);
        string resource = resourceId ?? entityName;

        return session.ExecuteAsync<IReadOnlyList<SankhyaActionButton>>(async (id, ct) =>
        {
            using JsonDocument document = await transport.SendJsonAsync(
                SankhyaServices.GetActions,
                w =>
                {
                    w.WriteStartObject("param");
                    w.WriteString("entityName", entityName);
                    w.WriteString("resourceID", resource);
                    w.WriteString("accessResourceID", resource);
                    w.WriteEndObject();
                },
                id,
                idempotent: true,
                ct);

            var buttons = new List<SankhyaActionButton>();
            if (!SankhyaJson.TryGetPath(document.RootElement, out JsonElement actions, "responseBody", "actions", "action")) return buttons;

            foreach (JsonElement action in SankhyaJson.Items(actions))
            {
                JsonElement config = action.TryGetProperty("actionConfig", out JsonElement c) ? c : default;
                string? javaClass = null;
                int? module = null;
                if (config.ValueKind == JsonValueKind.Object && config.TryGetProperty("javaCall", out JsonElement java))
                {
                    javaClass = SankhyaJson.Text(java, "className");
                    module = int.TryParse(SankhyaJson.Text(java, "codModulo"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) ? m : null;
                }

                var prompts = new List<SankhyaActionPrompt>();
                if (config.ValueKind == JsonValueKind.Object && SankhyaJson.TryGetPath(config, out JsonElement p, "params", "promptParam"))
                    prompts.AddRange(SankhyaJson.Items(p).Select(x => new SankhyaActionPrompt(
                        SankhyaJson.Text(x, "name") ?? "",
                        SankhyaJson.Text(x, "label"),
                        SankhyaJson.Text(x, "paramType"),
                        SankhyaJson.Text(x, "required") is "true" or "S")));

                buttons.Add(new SankhyaActionButton(
                    int.Parse(SankhyaJson.Text(action, "actionID") ?? "0", CultureInfo.InvariantCulture),
                    SankhyaJson.Text(action, "type"),
                    SankhyaJson.Text(action, "description"),
                    javaClass,
                    module,
                    prompts,
                    config.ValueKind == JsonValueKind.Undefined ? "{}" : config.GetRawText()));
            }

            return buttons;
        }, cancellationToken);
    }

    public Task<SankhyaActionResult> ExecuteJavaAsync(int actionId, SankhyaActionRequest? request = null, CancellationToken cancellationToken = default)
    {
        request ??= new SankhyaActionRequest();
        var answers = new Dictionary<int, bool>(request.Confirmations);
        var answered = new List<(int Sequence, string Name, bool Value)>();

        return session.ExecuteAsync(async (id, ct) =>
        {
            for (int round = 0; round < MaxConfirmationRounds; round++)
            {
                using JsonDocument document = await SendAsync(w => WriteJavaCall(w, actionId, request, answered), id, ct);
                SankhyaActionResult result = Interpret(document.RootElement);
                if (result.Kind != SankhyaActionResultKind.Confirmation || !answers.Remove(result.Confirmation!.Sequence, out bool answer))
                    return result;

                answered.Add((result.Confirmation.Sequence, result.Confirmation.YesNo ? "__ESCOLHA_SIMNAO__" : "__CONFIRMACAO__", answer));
            }

            throw new SankhyaException(
                $"O botão {actionId} pediu mais de {MaxConfirmationRounds} confirmações.", null, SankhyaServices.ExecuteJava);
        }, cancellationToken);
    }

    private async Task<JsonDocument> SendAsync(Action<Utf8JsonWriter> body, string sessionId, CancellationToken ct)
    {
        if (transport is ISankhyaTransportExtras extras)
            return await extras.SendJsonUncheckedAsync(SankhyaServices.ExecuteJava, body, sessionId, ct);

        // Transporte próprio: sem acesso ao status 0, o erro da rotina chega como exceção.
        try
        {
            return await transport.SendJsonAsync(SankhyaServices.ExecuteJava, body, sessionId, idempotent: false, ct);
        } catch (SankhyaException ex) when (ex.Status == "0")
        {
            return SankhyaJson.Build(w =>
            {
                w.WriteString("status", "0");
                w.WriteString("statusMessage", ex.Message);
                if (ex.TsErrorCode == null) return;
                w.WriteStartObject("tsError");
                w.WriteString("tsErrorCode", ex.TsErrorCode);
                w.WriteEndObject();
            });
        }
    }

    private static void WriteJavaCall(Utf8JsonWriter w, int actionId, SankhyaActionRequest request, List<(int Sequence, string Name, bool Value)> answered)
    {
        w.WriteStartObject("javaCall");
        w.WriteString("actionID", actionId.ToString(CultureInfo.InvariantCulture));
        w.WriteString("refreshType", request.RefreshType);

        if (request.Parameters.Count > 0 || answered.Count > 0)
        {
            w.WriteStartObject("params");
            w.WriteStartArray("param");
            foreach (SankhyaActionParameter p in request.Parameters)
            {
                w.WriteStartObject();
                w.WriteString("type", p.Type);
                w.WriteString("paramName", p.Name);
                w.WriteString("$", p.Value ?? "");
                w.WriteEndObject();
            }

            foreach ((int sequence, string name, bool value) in answered)
            {
                w.WriteStartObject();
                w.WriteString("type", "S");
                w.WriteString("sequence", sequence.ToString(CultureInfo.InvariantCulture));
                w.WriteString("paramName", name);
                w.WriteString("$", value ? "S" : "N");
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        if (request.Master != null) w.WriteString("masterEntityName", request.MasterEntityName ?? "");

        if (request.Master != null || request.Rows.Count > 0)
        {
            w.WriteStartObject("rows");
            w.WriteStartArray("row");
            if (request.Master != null) WriteRow(w, request.Master, master: true, request.MasterEntityName);
            foreach (IReadOnlyDictionary<string, object?> row in request.Rows) WriteRow(w, row, master: false, null);
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteRow(Utf8JsonWriter w, IReadOnlyDictionary<string, object?> row, bool master, string? entityName)
    {
        w.WriteStartObject();
        if (master)
        {
            w.WriteString("master", "S");
            w.WriteString("entityName", entityName ?? "");
        }

        w.WriteStartArray("field");
        foreach ((string field, object? value) in row)
        {
            w.WriteStartObject();
            w.WriteString("fieldName", field);
            w.WriteString("$", SankhyaValues.Format(value));
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    internal static SankhyaActionResult Interpret(JsonElement root)
    {
        string status = root.TryGetProperty("status", out JsonElement s) ? s.ToString() : "";
        // Em JSON a mensagem do executeJava é texto puro: não tente decodificar base64 (card do sankhya-ai acao-java).
        string? message = root.TryGetProperty("statusMessage", out JsonElement m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        string? code = SankhyaJson.TryGetPath(root, out JsonElement c, "tsError", "tsErrorCode") ? c.ToString() : null;

        if (status == "3")
            throw new SankhyaSessionExpiredException(message ?? "Sessão expirada.", status, SankhyaServices.ExecuteJava, code);

        if (status == "0" && root.TryGetProperty("clientEvents", out JsonElement events))
        {
            foreach (JsonElement ev in SankhyaJson.Items(events.ValueKind == JsonValueKind.Object && events.TryGetProperty("clientEvent", out JsonElement inner) ? inner : events))
            {
                if (SankhyaJson.Text(ev, "id") != ConfirmEvent || !ev.TryGetProperty("event", out JsonElement e)) continue;
                var confirmation = new SankhyaActionConfirmation(
                    int.Parse(SankhyaJson.Text(e, "sequence") ?? "0", CultureInfo.InvariantCulture),
                    SankhyaJson.TryGetPath(e, out JsonElement t, "title", "$") ? t.GetString() : SankhyaJson.Text(e, "title"),
                    SankhyaJson.TryGetPath(e, out JsonElement msg, "message", "$") ? msg.GetString() : SankhyaJson.Text(e, "message"),
                    SankhyaJson.Text(e, "showNoOption") == "S");
                return new SankhyaActionResult(SankhyaActionResultKind.Confirmation, status, null, false, code, null, confirmation);
            }
        }

        if (status == "0")
        {
            bool custom = message?.StartsWith(CustomRulePrefix, StringComparison.Ordinal) == true;
            string? routine = null;
            if (root.TryGetProperty("personalizationMessage", out JsonElement pm) && pm.ValueKind == JsonValueKind.String)
            {
                try
                {
                    string decoded = Encoding.Latin1.GetString(Convert.FromBase64String(pm.GetString()!));
                    System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(decoded, @"Nome:\s*</b>\s*([^\s<]+)");
                    routine = match.Success ? match.Groups[1].Value : null;
                } catch (FormatException)
                {
                    // personalizationMessage fora do formato conhecido: segue sem a rotina.
                }
            }

            return new SankhyaActionResult(
                SankhyaActionResultKind.Error, status, custom ? message![CustomRulePrefix.Length..] : message, custom, code, routine, null);
        }

        return status == "2"
                   ? new SankhyaActionResult(SankhyaActionResultKind.Message, status, message, false, code, null, null)
                   : new SankhyaActionResult(SankhyaActionResultKind.Completed, status, string.IsNullOrEmpty(message) ? null : message, false, code, null, null);
    }
}
