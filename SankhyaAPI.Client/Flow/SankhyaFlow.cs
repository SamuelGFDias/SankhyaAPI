using System.Text.Json;
using SankhyaAPI.Client.Session;
using SankhyaAPI.Client.Transport;
using SankhyaAPI.Client.Utils;

namespace SankhyaAPI.Client.Flow;

/// <summary>
/// Tarefa de usuário de uma instância do Sankhya Flow (<c>TWFITAR</c>).
/// </summary>
/// <param name="ProcessId">Código do processo (<c>CODPRN</c>).</param>
/// <param name="ProcessInstanceId">Instância (<c>IDINSTPRN</c>).</param>
/// <param name="TaskInstanceId">Instância da tarefa (<c>IDINSTTAR</c>).</param>
/// <param name="TaskElementId">Id do elemento da tarefa no BPMN (<c>IDELEMENTO</c>).</param>
/// <param name="ProcessVersion">Versão do processo.</param>
public sealed record SankhyaFlowTask(int ProcessId, long ProcessInstanceId, long TaskInstanceId, string TaskElementId, int ProcessVersion = 1);

/// <summary>
/// Próxima tarefa de quem chamou, quando o fluxo a cria.
/// </summary>
/// <param name="IsOwner"><c>true</c>: o usuário é dono; <c>false</c>: é candidato (pegue com <see cref="ISankhyaFlow.AssignTaskAsync"/>).</param>
public sealed record SankhyaFlowNextTask(long? TaskInstanceId, string? TaskName, bool IsOwner, string? Message);

/// <summary>
/// Resultado de <see cref="ISankhyaFlow.StartProcessAsync"/>.
/// </summary>
public sealed record SankhyaFlowStart(long ProcessInstanceId, SankhyaFlowNextTask? NextTask);

/// <summary>
/// Sankhya Flow em execução (módulo <c>workflow</c>): iniciar processo, pegar, preencher e concluir tarefa, cancelar
/// solicitação. Todas as operações gravam e não são repetidas em falha de transporte.
/// </summary>
public interface ISankhyaFlow
{
    /// <summary>
    /// Inicia uma instância de processo publicado (<c>ListaTarefaSP.startProcess</c>) com os valores do formulário de início
    /// (variável → valor; datas <c>dd/MM/yyyy</c>). O formulário vai sempre, mesmo vazio: sem ele o servidor responde
    /// sucesso e não cria a instância.
    /// </summary>
    Task<SankhyaFlowStart> StartProcessAsync(
        int processId,
        IReadOnlyDictionary<string, object?>? startValues = null,
        int processVersion = 1,
        CancellationToken cancellationToken = default);

    /// <summary>"Pegar tarefa" (<paramref name="release"/> falso) ou "Deixar tarefa" (<c>ListaTarefaSP.setAssigneeTask</c>). Só serve a quem é candidato.</summary>
    Task AssignTaskAsync(SankhyaFlowTask task, bool release = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Grava o formulário da tarefa (<c>DatasetSP.save</c> na entidade <c>PROCESS_&lt;cod&gt;_VERSION_&lt;v&gt;_TASK_&lt;elemento&gt;</c>).
    /// Chame antes de <see cref="FinishTaskAsync"/>.
    /// </summary>
    Task SaveTaskFormAsync(SankhyaFlowTask task, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default);

    /// <summary>
    /// Conclui a tarefa e avança o fluxo (<c>ListaTarefaSP.finishTask</c>). Devolve a próxima tarefa do usuário, ou
    /// <c>null</c> (fim, timer, tarefa de outro). Erro numa tarefa de serviço seguinte desfaz a conclusão.
    /// </summary>
    Task<SankhyaFlowNextTask?> FinishTaskAsync(SankhyaFlowTask task, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cancela uma solicitação em execução (<c>AcompanhamentoSolicitacoesSP.cancelarSolicitacao</c>). Só quem a abriu cancela.
    /// </summary>
    /// <param name="cancelledBy">CODUSU de quem cancela (o usuário que abriu a solicitação).</param>
    Task CancelRequestAsync(long processInstanceId, string observation, int cancelledBy, CancellationToken cancellationToken = default);
}

internal sealed class SankhyaFlow(ISankhyaTransport transport, ISankhyaSession session) : ISankhyaFlow
{
    internal const string TaskWorker = "br.com.sankhya.workflow.model.services.TarefasDatasetSPWorker";

    public async Task<SankhyaFlowStart> StartProcessAsync(
        int processId,
        IReadOnlyDictionary<string, object?>? startValues = null,
        int processVersion = 1,
        CancellationToken cancellationToken = default)
    {
        return await SendAsync(SankhyaServices.FlowStart, w =>
        {
            w.WriteStartObject("param");
            w.WriteNumber("codPrn", processId);
            w.WriteStartObject("formulario");
            w.WriteStartArray("embarcado");
            w.WriteStartObject();
            w.WriteString("entityName", $"PROCESS_{processId}_VERSION_{processVersion}");
            w.WriteStartArray("records");
            w.WriteStartObject();
            w.WriteStartArray("record");
            foreach ((string name, object? value) in startValues ?? new Dictionary<string, object?>())
            {
                w.WriteStartObject();
                w.WriteString("name", name);
                w.WriteString("value", SankhyaValues.Format(value));
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteStartArray("detalhes");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteStartArray("configFields");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteNull("telas");
            w.WriteEndObject();
        }, body =>
        {
            long instance = SankhyaJson.Long(body, "IDINSTPRN")
                         ?? throw new Exceptions.SankhyaException(
                                "O Sankhya não criou a instância (resposta sem IDINSTPRN). Confira se o processo está publicado e o formulário de início.",
                                "1",
                                SankhyaServices.NameOf(SankhyaServices.FlowStart));
            return new SankhyaFlowStart(instance, NextTask(body, "mensagem"));
        }, cancellationToken);
    }

    public Task AssignTaskAsync(SankhyaFlowTask task, bool release = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SendAsync(SankhyaServices.FlowAssign, w =>
        {
            w.WriteStartObject("param");
            w.WriteString("type", release ? "remove" : "add");
            w.WriteStartArray("tarefas");
            w.WriteStartObject();
            w.WriteNumber("processId", task.ProcessId);
            w.WriteNumber("processVersion", task.ProcessVersion);
            w.WriteNumber("processInstanceId", task.ProcessInstanceId);
            w.WriteNumber("taskInstanceId", task.TaskInstanceId);
            w.WriteString("taskIdElemento", task.TaskElementId);
            w.WriteStartArray("fieldsPk");
            w.WriteStringValue("IDINSTPRN");
            w.WriteStringValue("IDINSTTAR");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }, _ => true, cancellationToken);
    }

    public Task SaveTaskFormAsync(SankhyaFlowTask task, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(values);
        List<string> fields = values.Keys.ToList();

        return SendAsync(SankhyaServices.DatasetSave, w =>
        {
            w.WriteString("dataSetID", "X01");
            w.WriteString("entityName", $"PROCESS_{task.ProcessId}_VERSION_{task.ProcessVersion}_TASK_{task.TaskElementId}");
            w.WriteBoolean("standAlone", false);
            w.WriteStartArray("fields");
            w.WriteStringValue("IDINSTTAR");
            w.WriteStringValue("IDINSTPRN");
            foreach (string field in fields) w.WriteStringValue(field);
            w.WriteEndArray();
            w.WriteStartArray("records");
            w.WriteStartObject();
            w.WriteStartObject("pk");
            w.WriteEndObject();
            w.WriteStartObject("values");
            for (int i = 0; i < fields.Count; i++) w.WriteString((i + 2).ToString(System.Globalization.CultureInfo.InvariantCulture), SankhyaValues.Format(values[fields[i]]));
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteString("workerClass", TaskWorker);
            w.WriteStartObject("txProperties");
            w.WriteNumber("processId", task.ProcessId);
            w.WriteNumber("processVersion", task.ProcessVersion);
            w.WriteNumber("processInstanceId", task.ProcessInstanceId);
            w.WriteNumber("taskInstanceId", task.TaskInstanceId);
            w.WriteString("taskIdElemento", task.TaskElementId);
            w.WriteEndObject();
        }, _ => true, cancellationToken);
    }

    public Task<SankhyaFlowNextTask?> FinishTaskAsync(SankhyaFlowTask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        return SendAsync(SankhyaServices.FlowFinish, w =>
        {
            w.WriteStartObject("param");
            w.WriteNumber("processId", task.ProcessId);
            w.WriteNumber("processInstanceId", task.ProcessInstanceId);
            w.WriteNumber("taskInstanceId", task.TaskInstanceId);
            w.WriteString("taskIdElemento", task.TaskElementId);
            w.WriteEndObject();
        }, body => NextTask(body, "message"), cancellationToken);
    }

    public Task CancelRequestAsync(long processInstanceId, string observation, int cancelledBy, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observation);
        return SendAsync(SankhyaServices.FlowCancel, w =>
        {
            w.WriteStartObject("params");
            w.WriteString("observacao", observation);
            w.WriteNumber("respCancelamento", cancelledBy);
            w.WriteNumber("idinstprn", processInstanceId);
            w.WriteEndObject();
        }, _ => true, cancellationToken);
    }

    private static SankhyaFlowNextTask? NextTask(JsonElement body, string property)
    {
        if (!SankhyaJson.TryGetPath(body, out JsonElement message, property) || message.ValueKind != JsonValueKind.Object) return null;
        long? task = SankhyaJson.Long(message, "IDINSTTAR");
        string? text = SankhyaJson.Text(message, "mensagem");
        if (task == null && text == null) return null;
        return new SankhyaFlowNextTask(task, SankhyaJson.Text(message, "taskName"), SankhyaJson.Text(message, "owner") == "true", text);
    }

    private Task<T> SendAsync<T>(string serviceName, Action<Utf8JsonWriter> write, Func<JsonElement, T> read, CancellationToken cancellationToken) =>
        session.ExecuteAsync(async (id, ct) =>
        {
            using JsonDocument document = await transport.SendJsonAsync(serviceName, write, id, idempotent: false, ct);
            JsonElement body = document.RootElement.TryGetProperty("responseBody", out JsonElement b) ? b : default;
            return read(body);
        }, cancellationToken);
}
