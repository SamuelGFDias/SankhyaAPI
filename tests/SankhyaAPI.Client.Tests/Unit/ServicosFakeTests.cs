using System.Text.Json;
using System.Xml.Linq;
using SankhyaAPI.Client.Actions;
using SankhyaAPI.Client.Datasets;
using SankhyaAPI.Client.Exceptions;
using SankhyaAPI.Client.Flow;
using SankhyaAPI.Client.Notes;
using SankhyaAPI.Client.Reports;

namespace SankhyaAPI.Client.Tests.Unit;

/// <summary>
/// Serviços além do CRUD: transporte (status 2, módulos, upload), botões de ação, dicionário, notas, Flow, datasets,
/// relatórios e consulta com parâmetros. Corpos e respostas no formato verificado na homologação (sankhya-ai, docs/api).
/// </summary>
public class ServicosFakeTests : IDisposable
{
    private const string Query = "DbExplorerSP.executeQuery";
    private readonly SankhyaFakeServer _fake = new();

    public void Dispose() => _fake.Dispose();

    private static XElement Corpo(WireMock.Logging.ILogEntry call) => XElement.Parse(call.RequestMessage!.Body!);

    private static JsonElement Json(WireMock.Logging.ILogEntry call) => JsonDocument.Parse(call.RequestMessage!.Body!).RootElement;

    // ---- transporte ----

    [Fact]
    public async Task Status_2_e_sucesso_com_mensagem()
    {
        _fake.WithStatus("Qualquer.servico", "2", $"<statusMessage><![CDATA[{SankhyaFakeServer.Base64("Feito, com aviso")}]]></statusMessage><responseBody/>");
        await using SankhyaClient cliente = _fake.CreateClient();

        var resposta = await cliente.Session.ExecuteAsync((id, ct) => cliente.Transport.SendXmlAsync("Qualquer.servico", [], id, false, ct));

        Assert.Equal("2", resposta.Status);
        Assert.Equal("Feito, com aviso", resposta.Message);
    }

    [Fact]
    public async Task Servico_de_modulo_vai_para_o_modulo_com_mgeSession_e_nome_sem_prefixo()
    {
        _fake.WithModuleXml("mgecom", "CACSP.confirmarNota", "<responseBody><pk><NUNOTA>10</NUNOTA></pk></responseBody>");
        await using SankhyaClient cliente = _fake.CreateClient();

        await cliente.Session.ExecuteAsync((id, ct) => cliente.Transport.SendXmlAsync("mgecom@CACSP.confirmarNota", [new XElement("nota")], id, false, ct));

        var chamada = Assert.Single(_fake.Calls("CACSP.confirmarNota"));
        Assert.Equal("/mgecom/service.sbr", chamada.RequestMessage!.Path);
        Assert.Equal(SankhyaFakeServer.SessionId, chamada.RequestMessage.Query!["mgeSession"].Single());
        Assert.Equal("CACSP.confirmarNota", Corpo(chamada).Attribute("serviceName")!.Value);
    }

    [Theory]
    [InlineData("@CACSP.x")]
    [InlineData("mge com@CACSP.x")]
    [InlineData("mgecom@")]
    public async Task Prefixo_de_modulo_invalido_e_recusado(string servico)
    {
        await using SankhyaClient cliente = _fake.CreateClient();
        await Assert.ThrowsAsync<ArgumentException>(() => cliente.Session.ExecuteAsync((id, ct) => cliente.Transport.SendXmlAsync(servico, [], id, false, ct)));
    }

    [Fact]
    public async Task Erro_de_servico_de_nota_sem_erro_tecnico_e_regra_de_negocio()
    {
        _fake.WithModuleXml("mgecom", "CACSP.confirmarNota",
            $"<statusMessage><![CDATA[{SankhyaFakeServer.Base64("Base de Numeração da TOP marcada para Manual e o número não foi informado.")}]]></statusMessage>", "0");
        await using SankhyaClient cliente = _fake.CreateClient();

        var ex = await Assert.ThrowsAsync<SankhyaBusinessRuleException>(() => cliente.Notes.ConfirmAsync(10));
        Assert.Equal("CACSP.confirmarNota", ex.ServiceName);
    }

    // ---- botões de ação ----

    [Fact]
    public async Task ListAsync_le_botoes_com_um_ou_varios_parametros()
    {
        _fake.WithJson("ActionButtonsSP.getActions", """
            {"actions":{"action":[
              {"actionID":"375","type":"RJ","description":"Validar CPF","actionConfig":{"javaCall":{"codModulo":"19","className":"br.x.ValidaCpf","entityName":"Regiao"},"params":{"promptParam":{"label":"CPF","name":"CPF","required":"true","paramType":"S"}}}},
              {"actionID":"376","type":"SC","description":"Script","actionConfig":{"runScript":{"$":"x"}}}]}}
            """);
        await using SankhyaClient cliente = _fake.CreateClient();

        var botoes = await cliente.Actions.ListAsync("Regiao");

        Assert.Equal(2, botoes.Count);
        Assert.Equal(375, botoes[0].Id);
        Assert.Equal("br.x.ValidaCpf", botoes[0].JavaClass);
        Assert.Equal(19, botoes[0].ModuleCode);
        var p = Assert.Single(botoes[0].Parameters);
        Assert.Equal(("CPF", "S", true), (p.Name, p.Type, p.Required));
        Assert.Empty(botoes[1].Parameters);
        Assert.Equal("Regiao", Json(_fake.Calls("ActionButtonsSP.getActions")[0]).GetProperty("requestBody").GetProperty("param").GetProperty("resourceID").GetString());
    }

    [Fact]
    public async Task ExecuteJava_status_2_e_mensagem_e_envia_parametros_e_linhas()
    {
        _fake.WithJson("ActionButtonsSP.executeJava", status: "2", statusMessage: "RXNjcmV2YQ==");
        await using SankhyaClient cliente = _fake.CreateClient();

        var resultado = await cliente.Actions.ExecuteJavaAsync(412, new SankhyaActionRequest()
            .With(SankhyaActionParameter.Integer("INT", 42))
            .With(SankhyaActionParameter.Date("DATA", new DateOnly(2026, 12, 1)))
            .WithRow(new Dictionary<string, object?> { ["CODREG"] = 10000 }));

        Assert.Equal(SankhyaActionResultKind.Message, resultado.Kind);
        Assert.True(resultado.Succeeded);
        Assert.Equal("RXNjcmV2YQ==", resultado.Message); // texto puro: não decodifica "talvez base64"
        JsonElement call = Json(_fake.Calls("ActionButtonsSP.executeJava")[0]).GetProperty("requestBody").GetProperty("javaCall");
        Assert.Equal("412", call.GetProperty("actionID").GetString());
        JsonElement[] ps = call.GetProperty("params").GetProperty("param").EnumerateArray().ToArray();
        Assert.Equal(("I", "INT", "42"), (ps[0].GetProperty("type").GetString(), ps[0].GetProperty("paramName").GetString(), ps[0].GetProperty("$").GetString()));
        Assert.Equal("01/12/2026", ps[1].GetProperty("$").GetString());
        Assert.Equal("10000", call.GetProperty("rows").GetProperty("row")[0].GetProperty("field")[0].GetProperty("$").GetString());
    }

    [Fact]
    public async Task ExecuteJava_mostraErro_vira_resultado_de_erro_sem_excecao()
    {
        _fake.WithJson("ActionButtonsSP.executeJava", status: "0", statusMessage: "<b>Regra Personalizada:</b><br>CPF inválido",
            extraJson: """ "tsError":{"tsErrorCode":"CORE_E01128"},"personalizationMessage":"PGI+VGlwbzo8L2I+IFJvdGluYSBqYXZhPGJyLz4gPGI+Tm9tZTogPC9iPiBici5YLlZhbGlkYQ==" """);
        await using SankhyaClient cliente = _fake.CreateClient();

        var resultado = await cliente.Actions.ExecuteJavaAsync(412);

        Assert.Equal(SankhyaActionResultKind.Error, resultado.Kind);
        Assert.Equal("CPF inválido", resultado.Message);
        Assert.True(resultado.IsCustomRule);
        Assert.Equal("CORE_E01128", resultado.TsErrorCode);
        Assert.Equal("br.X.Valida", resultado.Routine);
    }

    [Fact]
    public async Task ExecuteJava_confirmacao_sem_resposta_volta_o_pedido()
    {
        _fake.WithJson("ActionButtonsSP.executeJava", status: "0", statusMessage: "Erro interno: ClientEvents não registrados",
            extraJson: """ "clientEvents":[{"id":"br.com.sankhya.actionbutton.clientconfirm","event":{"sequence":"1","title":{"$":"Atenção"},"message":{"$":"Continuar?"},"showNoOption":"S"}}]""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var resultado = await cliente.Actions.ExecuteJavaAsync(412);

        Assert.Equal(SankhyaActionResultKind.Confirmation, resultado.Kind);
        Assert.Equal(new SankhyaActionConfirmation(1, "Atenção", "Continuar?", true), resultado.Confirmation);
    }

    // ---- dicionário ----

    [Fact]
    public async Task Dicionario_le_tabela_entidades_e_campos()
    {
        _fake.WithQueryWhen("FROM TDDTAB WHERE NOMETAB", """[{"name":"NOMETAB","order":1},{"name":"DESCRTAB","order":2},{"name":"ADICIONAL","order":3}]""", """[["TGFPAR","Parceiros","N"]]""")
             .WithQueryWhen("FROM TDDINS", """[{"name":"NOMEINSTANCIA","order":1},{"name":"DESCRINSTANCIA","order":2},{"name":"RAIZ","order":3},{"name":"RESOURCEID","order":4}]""", """[["Parceiro","Parceiro","S",""]]""")
             .WithQueryWhen("FROM TDDCAM C WHERE", """[{"name":"NUCAMPO","order":1},{"name":"NOMECAMPO","order":2},{"name":"DESCRCAMPO","order":3},{"name":"TIPCAMPO","order":4},{"name":"TAMANHO","order":5},{"name":"CALCULADO","order":6},{"name":"ADICIONAL","order":7},{"name":"TEMOPCOES","order":8}]""",
                 """[[100,"TIPPESSOA","Tipo de pessoa","S",1,"N","N","S"]]""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var tabela = await cliente.Dictionary.GetTableAsync("tgfpar");

        Assert.NotNull(tabela);
        Assert.Equal("Parceiros", tabela.Table.Description);
        Assert.True(Assert.Single(tabela.Entities).IsRoot);
        var campo = Assert.Single(tabela.Fields);
        Assert.Equal((100L, "TIPPESSOA", 1, true), (campo.Number, campo.Name, campo.Size, campo.HasOptions));
        Assert.Contains(_fake.Calls(Query), c => Json(c).GetProperty("requestBody").GetProperty("sql").GetString()!.Contains("NOMETAB = 'TGFPAR'"));
    }

    // ---- notas ----

    [Fact]
    public async Task Incluir_nota_le_TIPMOV_da_TOP_e_monta_cabecalho_e_itens()
    {
        _fake.WithQuery("""[{"name":"TIPMOV","order":1}]""", """[["P"]]""")
             .WithModuleXml("mgecom", "CACSP.incluirNota", "<responseBody><pk><NUNOTA>2051639</NUNOTA></pk></responseBody>");
        await using SankhyaClient cliente = _fake.CreateClient();

        long nunota = await cliente.Notes.CreateAsync(
            new Dictionary<string, object?> { ["CODEMP"] = 1, ["CODTIPOPER"] = 7, ["DTNEG"] = new DateOnly(2026, 12, 11) },
            [new Dictionary<string, object?> { ["CODPROD"] = 3721, ["QTDNEG"] = 1.5m }]);

        Assert.Equal(2051639, nunota);
        XElement nota = Corpo(_fake.Calls("CACSP.incluirNota")[0]).Element("requestBody")!.Element("nota")!;
        XElement cab = nota.Element("cabecalho")!;
        Assert.Equal("P", cab.Element("TIPMOV")!.Value);
        Assert.Equal("11/12/2026", cab.Element("DTNEG")!.Value);
        Assert.Equal("", cab.Element("NUNOTA")!.Value);
        Assert.Equal("True", nota.Element("itens")!.Attribute("INFORMARPRECO")!.Value);
        Assert.Equal("1.5", nota.Element("itens")!.Element("item")!.Element("QTDNEG")!.Value);
    }

    [Fact]
    public async Task Salvar_item_preenche_desconto_e_total()
    {
        _fake.WithModuleXml("mgecom", "CACSP.incluirAlterarItemNota", "<responseBody><pk><NUNOTA>10</NUNOTA><SEQUENCIA>2</SEQUENCIA></pk></responseBody>");
        await using SankhyaClient cliente = _fake.CreateClient();

        int seq = await cliente.Notes.SaveItemAsync(10, new Dictionary<string, object?> { ["CODPROD"] = 1, ["QTDNEG"] = 2, ["VLRUNIT"] = 10.5m });

        Assert.Equal(2, seq);
        XElement item = Corpo(_fake.Calls("CACSP.incluirAlterarItemNota")[0]).Descendants("item").Single();
        Assert.Equal(("0", "0", "21.0"), (item.Element("PERCDESC")!.Value, item.Element("VLRDESC")!.Value, item.Element("VLRTOT")!.Value));
        Assert.Equal("", item.Element("SEQUENCIA")!.Value);
    }

    [Fact]
    public async Task Confirmar_com_liberacao_pendente_nao_e_confirmada()
    {
        _fake.WithModuleXml("mgecom", "CACSP.confirmarNota", """
            <responseBody><pk><NUNOTA>2051642</NUNOTA></pk><avisos><aviso>Liberação pendente para Confirmação.</aviso></avisos>
            <liberacoes><liberacao chave="2051642" evento="18" descricaoEvento="Confirmação de Nota" tabela="TGFCAB" sequencia="0" seqCascata="0" liberador="0" valorAtual="1.0000" valorLiberado="0.0000"/></liberacoes></responseBody>
            """)
             .WithQuery("""[{"name":"STATUSNOTA","order":1}]""", """[["A"]]""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var r = await cliente.Notes.ConfirmAsync(2051642);

        Assert.False(r.Confirmed);
        Assert.Equal("Liberação pendente para Confirmação.", Assert.Single(r.Warnings));
        var lib = Assert.Single(r.PendingReleases);
        Assert.Equal((2051642L, 18, "TGFCAB", 1.0m), (lib.Key, lib.Event, lib.Table, lib.CurrentValue));
    }

    [Fact]
    public async Task Faturar_monta_o_pedido_da_tela_e_le_as_notas_geradas()
    {
        _fake.WithModuleXml("mgecom", "SelecaoDocumentoSP.faturar", """<responseBody><notas tipMov="V" vlrNotaFat="21.0" numNotaFat="0"><nota>2051643</nota></notas></responseBody>""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var r = await cliente.Notes.InvoiceAsync([2051639], new SankhyaInvoiceRequest(117, new DateOnly(2026, 12, 11), "1"));

        Assert.Equal([2051643L], r.Notes);
        Assert.Equal(("V", 21.0m), (r.MovementType, r.Total));
        XElement notas = Corpo(_fake.Calls("SelecaoDocumentoSP.faturar")[0]).Descendants("notas").Single();
        Assert.Equal(("117", "11/12/2026", "1"), (notas.Attribute("codTipOper")!.Value, notas.Attribute("dtFaturamento")!.Value, notas.Attribute("serie")!.Value));
        Assert.NotNull(notas.Element("notasComMoeda"));
        Assert.Equal("2051639", notas.Element("nota")!.Value);
    }

    [Fact]
    public async Task Cancelar_devolve_o_total_e_liberacao_fica_no_mge()
    {
        _fake.WithModuleXml("mgecom", "CACSP.cancelarNota", """<responseBody><resultadoCancelamento totalNotasCanceladas="1" gerouRecebimento="false"/></responseBody>""")
             .WithRawXml("LiberacaoLimitesSP.liberarNegarLimites", "<responseBody/>");
        await using SankhyaClient cliente = _fake.CreateClient();

        Assert.Equal(1, await cliente.Notes.CancelAsync([10], "Teste"));
        await cliente.Notes.DecideReleaseAsync(new SankhyaReleaseDecision(10, 18, true, 1m) { UserCode = 5 });

        Assert.Equal("/mge/service.sbr", _fake.Calls("LiberacaoLimitesSP.liberarNegarLimites")[0].RequestMessage!.Path);
        XElement p = Corpo(_fake.Calls("LiberacaoLimitesSP.liberarNegarLimites")[0]).Descendants("params").Single();
        Assert.Equal(("5", "S", "18"), (p.Attribute("usuario")!.Value, p.Attribute("liberar")!.Value, p.Element("item")!.Attribute("evento")!.Value));
    }

    // ---- Flow ----

    [Fact]
    public async Task Iniciar_processo_manda_o_formulario_e_le_a_proxima_tarefa()
    {
        _fake.WithJson("ListaTarefaSP.startProcess", """{"IDINSTPRN":98145,"mensagem":{"mensagem":"Você é dono","owner":true,"IDINSTTAR":98170,"IDINSTPRN":98145,"taskName":"Preencher"}}""", module: "workflow");
        await using SankhyaClient cliente = _fake.CreateClient();

        var r = await cliente.Flow.StartProcessAsync(11, new Dictionary<string, object?> { ["VALOR"] = 4500.50m });

        Assert.Equal(98145, r.ProcessInstanceId);
        Assert.Equal(new SankhyaFlowNextTask(98170, "Preencher", true, "Você é dono"), r.NextTask);
        var chamada = _fake.Calls("ListaTarefaSP.startProcess")[0];
        Assert.Equal("/workflow/service.sbr", chamada.RequestMessage!.Path);
        JsonElement emb = Json(chamada).GetProperty("requestBody").GetProperty("param").GetProperty("formulario").GetProperty("embarcado")[0];
        Assert.Equal("PROCESS_11_VERSION_1", emb.GetProperty("entityName").GetString());
        Assert.Equal("4500.50", emb.GetProperty("records")[0].GetProperty("record")[0].GetProperty("value").GetString());
    }

    [Fact]
    public async Task Iniciar_processo_sem_IDINSTPRN_e_erro()
    {
        _fake.WithJson("ListaTarefaSP.startProcess", "{}", module: "workflow");
        await using SankhyaClient cliente = _fake.CreateClient();

        await Assert.ThrowsAsync<SankhyaException>(() => cliente.Flow.StartProcessAsync(11));
    }

    [Fact]
    public async Task Concluir_tarefa_sem_proxima_devolve_null()
    {
        _fake.WithJson("ListaTarefaSP.finishTask", """{"message":{}}""", module: "workflow");
        await using SankhyaClient cliente = _fake.CreateClient();

        Assert.Null(await cliente.Flow.FinishTaskAsync(new SankhyaFlowTask(11, 98145, 98170, "Abrir")));
    }

    // ---- datasets ----

    [Fact]
    public async Task Dataset_save_indexa_valores_pela_ordem_dos_campos()
    {
        _fake.WithJson("DatasetSP.save", """{"total":"1","result":[["545","TITULO",null]]}""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var linhas = await cliente.Datasets.SaveAsync(new SankhyaDatasetSave("Gadget", "001", ["NUGDG", "TITULO", "CONFIG"],
            [new SankhyaDatasetRecord(new Dictionary<string, object?> { ["TITULO"] = "T" }, new Dictionary<string, object?> { ["NUGDG"] = 545 })]));

        Assert.Equal(["545", "TITULO", null], linhas[0]);
        JsonElement rec = Json(_fake.Calls("DatasetSP.save")[0]).GetProperty("requestBody").GetProperty("records")[0];
        Assert.Equal("T", rec.GetProperty("values").GetProperty("1").GetString());
        Assert.Equal("545", rec.GetProperty("pk").GetProperty("NUGDG").GetString());
    }

    [Fact]
    public async Task Upload_para_a_sessao_vai_em_multipart_com_a_chave()
    {
        _fake.WithSessionUpload().WithQuery("""[{"name":"VIVA","order":1}]""", "[[1]]");
        await using SankhyaClient cliente = _fake.CreateClient();

        await cliente.Datasets.UploadToSessionAsync("IMPORTAR_XML_ZIPXMLS", "conteudo"u8.ToArray(), "a.jar", asFileItem: true);

        var upload = _fake.AllCalls.Single(c => c.RequestMessage!.Path == "/mge/sessionUpload.mge").RequestMessage!;
        Assert.Equal("IMPORTAR_XML_ZIPXMLS", upload.Query!["sessionkey"].Single());
        Assert.Equal("S", upload.Query["fitem"].Single());
        Assert.Contains("name=\"arquivo\"; filename=\"a.jar\"", upload.Body);
    }

    // ---- relatórios ----

    [Fact]
    public async Task Parametros_do_relatorio_aceitam_um_ou_varios()
    {
        _fake.WithJson("VisualizadorRelatorios.requisitarParametros", """
            {"parametros":{"descricao":"R","parametro":{"classe":"java.math.BigDecimal","descricao":"Parceiro","nome":"P_INI","pesquisa":"true","requerido":"true","instancia":"Parceiro"}}}
            """);
        await using SankhyaClient cliente = _fake.CreateClient();

        var p = Assert.Single(await cliente.Reports.GetParametersAsync(473));

        Assert.Equal(new SankhyaReportParameterInfo("P_INI", "Parceiro", "java.math.BigDecimal", true, "Parceiro"), p);
    }

    [Fact]
    public async Task Relatorio_sem_dados_e_NotFound()
    {
        _fake.WithError("VisualizadorRelatorios.visualizarRelatorio", "Nenhuma página a apresentar. Verifique o filtro e tente novamente.");
        await using SankhyaClient cliente = _fake.CreateClient();

        var ex = await Assert.ThrowsAsync<SankhyaException>(() => cliente.Reports.GenerateAsync(473, []));
        Assert.Equal(SankhyaErrorKind.NotFound, ex.Kind);
    }

    [Fact]
    public async Task Relatorio_por_registro_manda_parametrosPK_e_othersPks()
    {
        _fake.WithReport("K1", [1, 2, 3]);
        await using SankhyaClient cliente = _fake.CreateClient();

        await using var arquivo = await cliente.Reports.GenerateForRecordsAsync(473, [[new ReportKeyParameter("CODEMP", "I", "1")], [new ReportKeyParameter("CODEMP", "I", "2")]]);

        XElement rel = Corpo(_fake.Calls("VisualizadorRelatorios.visualizarRelatorio")[0]).Descendants("relatorio").Single();
        Assert.Equal("PK_CODEMP", rel.Element("parametrosPK")!.Element("parametro")!.Attribute("nome")!.Value);
        Assert.Equal(["1", "2"], rel.Elements("othersPks").Select(o => o.Element("pk")!.Attribute("valor")!.Value));
    }

    // ---- consulta com parâmetros ----

    [Fact]
    public async Task Consulta_com_parametros_envia_os_binds_e_le_as_linhas()
    {
        _fake.WithRawXml("ExecQuerySP.execQuery", """
            <responseBody><metadata><column name="I"/><column name="D"/></metadata><entity><line><column name="I" value="2"/><column name="D"/></line></entity></responseBody>
            """);
        await using SankhyaClient cliente = _fake.CreateClient();

        var linhas = await cliente.Sql.QueryWithParametersAsync("SELECT ? AS I, ? AS D", [SankhyaQueryParameter.Integer(2), SankhyaQueryParameter.Date(new DateOnly(2026, 1, 31))]);

        var linha = Assert.Single(linhas);
        Assert.Equal("2", linha["I"]);
        Assert.Null(linha["D"]);
        XElement[] ps = Corpo(_fake.Calls("ExecQuerySP.execQuery")[0]).Descendants("param").ToArray();
        Assert.Equal(("I", "2"), (ps[0].Attribute("type")!.Value, ps[0].Attribute("value")!.Value));
        Assert.Equal("31/01/2026", ps[1].Attribute("value")!.Value);
    }

    [Fact]
    public async Task Consulta_com_parametros_com_erro_no_corpo_e_excecao()
    {
        _fake.WithRawXml("ExecQuerySP.execQuery", """<responseBody><queryExecResult ERRO="Nome de objeto 'X' inválido."/></responseBody>""");
        await using SankhyaClient cliente = _fake.CreateClient();

        var ex = await Assert.ThrowsAsync<SankhyaException>(() => cliente.Sql.QueryWithParametersAsync("SELECT 1 FROM X", []));
        Assert.Equal(SankhyaErrorKind.InvalidRequest, ex.Kind);
    }

    [Fact]
    public async Task Consulta_com_parametros_recusa_escrita()
    {
        await using SankhyaClient cliente = _fake.CreateClient();
        await Assert.ThrowsAsync<ArgumentException>(() => cliente.Sql.QueryWithParametersAsync("DELETE FROM X", []));
    }
}
