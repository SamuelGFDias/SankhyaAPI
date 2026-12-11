using System.Text;
using System.Text.Json;
using SankhyaAPI.Client.Attachments;
using SankhyaAPI.Client.Exceptions;

namespace SankhyaAPI.Client.Tests.Unit;

/// <summary>
/// Anexos de registros: aba Anexos (TSIATA, <c>Attach.*</c> e <c>uploadAnexo.mge</c>) e clipe (TSIANX,
/// <c>AnexoSistemaSP.*</c>). Corpos e respostas no formato verificado na homologação (sankhya-ai, docs/api/Attach.md e
/// AnexoSistemaSP.salvar.md).
/// </summary>
public class AnexosFakeTests : IDisposable
{
    private readonly SankhyaFakeServer _fake = new();

    public void Dispose() => _fake.Dispose();

    private const string AnexoDaNota = """
        {"anexos":{"anexo":{"CODATA":"123","SEQUENCIA":"0","TIPO":"N","DESCRICAO":"Comprovação","ARQUIVO":"ação.pdf","CODUSU":"7",
         "DTALTER":"19/11/2026 14:54","TIPOCONTEUDO":"P","TEMCONTEUDO":"S","EHARQUIVOREPOSITORIO":"N"}}}
        """;

    private const string AnexosDoClipe = """
        {"entities":{"total":"2","hasMoreResult":"false","metadata":{"fields":{"field":[{"name":"NUATTACH"},{"name":"DESCRICAO"},
         {"name":"NOMEARQUIVO"},{"name":"LINK"},{"name":"CHAVEARQUIVO"},{"name":"CODUSU"},{"name":"DHALTER"},{"name":"DHCAD"},
         {"name":"PKREGISTRO"},{"name":"NOMEINSTANCIA"}]}},
         "entity":[{"f0":{"$":"82254"},"f1":{"$":"Laudo"},"f2":{"$":"olá.txt"},"f3":{},"f4":{"$":"abc"},"f5":{"$":"0"},"f6":{},
                    "f7":{"$":"11/12/2026 13:07:48"},"f8":{"$":"10_2_ItemNota"},"f9":{"$":"ItemNota"}},
                   {"f0":{"$":"82255"},"f1":{"$":"Site"},"f2":{},"f3":{"$":"https://x"},"f4":{"$":"def"},"f5":{"$":"0"},"f6":{},
                    "f7":{"$":"11/12/2026 13:08:00"},"f8":{"$":"10_2_ItemNota"},"f9":{"$":"ItemNota"}}]}}
        """;

    private static JsonElement Json(WireMock.Logging.ILogEntry call) => JsonDocument.Parse(call.RequestMessage!.Body!).RootElement;

    private WireMock.Logging.ILogEntry[] Calls(string serviceName) =>
        _fake.AllCalls.Where(c => c.RequestMessage!.Query?.TryGetValue("serviceName", out var v) == true && v.Contains(serviceName)).ToArray();

    [Fact]
    public void Alvos_montam_a_chave_como_a_tela()
    {
        Assert.Equal("123", SankhyaAttachmentTarget.Note(123).RecordKey);
        Assert.Equal(("W", SankhyaAttachmentStore.Record), (SankhyaAttachmentTarget.ServiceOrder(5).Name, SankhyaAttachmentTarget.ServiceOrder(5).Store));
        Assert.Equal("10_2_ItemNota", SankhyaAttachmentTarget.NoteItem(10, 2).RecordKey);
        Assert.Equal("425371_Financeiro", SankhyaAttachmentTarget.Financial(425371).RecordKey);
        Assert.Equal("7_1_AD_TELA", SankhyaAttachmentTarget.Entity("AD_TELA", 7, 1).RecordKey);
        Assert.Equal(SankhyaAttachmentTarget.NoteItem(10, 2), SankhyaAttachmentTarget.Entity("ItemNota", 10L, 2));
        Assert.Throws<ArgumentException>(() => SankhyaAttachmentTarget.Entity("Financeiro"));
    }

    [Fact]
    public async Task Lista_da_aba_Anexos_le_um_ou_varios()
    {
        _fake.WithJson("Attach.load", AnexoDaNota);
        await using SankhyaClient cliente = _fake.CreateClient();

        SankhyaAttachment a = Assert.Single(await cliente.Attachments.ListAsync(SankhyaAttachmentTarget.Note(123)));

        Assert.Equal(("Comprovação", "ação.pdf", true, "P"), (a.Description, a.FileName, a.HasContent, a.ContentKind));
        Assert.Equal(new DateTime(2026, 11, 19, 14, 54, 0), a.ChangedAt);
        JsonElement criteria = Json(Calls("Attach.load").Single()).GetProperty("requestBody").GetProperty("criteria");
        Assert.Equal(("123", "0", "N"), (criteria.GetProperty("codata").GetString(), criteria.GetProperty("sequencia").GetString(), criteria.GetProperty("tipoAnexo").GetString()));
    }

    [Fact]
    public async Task Arquivo_na_aba_Anexos_carrega_e_salva_em_latin1_na_mesma_sessao()
    {
        _fake.WithAttachmentUploadPage().WithJson("Attach.load", AnexoDaNota).WithQuery("""[{"name":"VIVA","order":1}]""", "[[1]]");
        await using SankhyaClient cliente = _fake.CreateClient();

        SankhyaAttachment a = await cliente.Attachments.AddFileAsync(SankhyaAttachmentTarget.Note(123), "ação.pdf", "%PDF"u8.ToArray(), "Comprovação");

        Assert.Equal("Comprovação", a.Description);
        var paginas = _fake.AllCalls.Where(c => c.RequestMessage!.Path == "/mge/uploadAnexo.mge").Select(c => c.RequestMessage!).ToArray();
        Assert.Equal(2, paginas.Length);
        var q = paginas[0].Query!;
        Assert.Equal(("GET", "carregar", "123", "N", "0"), (paginas[0].Method, q["acao"]!.Single(), q["codata"]!.Single(), q["tipo"]!.Single(), q["sequencia"]!.Single()));
        Assert.Equal(("POST", "salvar"), (paginas[1].Method, paginas[1].Query!["acao"]!.Single()));
        byte[] corpo = paginas[1].BodyAsBytes!;
        Assert.True(Contem(corpo, Encoding.Latin1.GetBytes("Comprovação")), "descrição em ISO-8859-1");
        Assert.True(Contem(corpo, Encoding.Latin1.GetBytes("filename=\"ação.pdf\"")), "nome do arquivo em ISO-8859-1");
        Assert.True(Contem(corpo, "name=\"conteudo\""u8.ToArray()));
    }

    [Fact]
    public async Task Recusa_da_pagina_vira_excecao_classificada()
    {
        _fake.WithAttachmentUploadPage("Já existe um anexo com essa descrição.").WithQuery("""[{"name":"VIVA","order":1}]""", "[[1]]");
        await using SankhyaClient cliente = _fake.CreateClient();

        var ex = await Assert.ThrowsAsync<SankhyaException>(() =>
            cliente.Attachments.AddFileAsync(SankhyaAttachmentTarget.ServiceOrder(9), "m.pdf", new byte[] { 1 }, "Manual"));

        Assert.Equal(SankhyaErrorKind.DuplicateKey, ex.Kind);
        Assert.Equal("Já existe um anexo com essa descrição.", ex.Message);
    }

    [Fact]
    public async Task Descricao_da_aba_Anexos_tem_ate_50()
    {
        await using SankhyaClient cliente = _fake.CreateClient();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cliente.Attachments.AddFileAsync(SankhyaAttachmentTarget.Note(1), "a.pdf", new byte[] { 1 }, new string('x', 51)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cliente.Attachments.AddFileAsync(SankhyaAttachmentTarget.Note(1), "a.pdf", ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public async Task Link_na_aba_Anexos_usa_Attach_save()
    {
        _fake.WithJson("Attach.save").WithJson("Attach.load", """
            {"anexos":{"anexo":{"DESCRICAO":"Manual","ARQUIVO":"https://x","TIPOCONTEUDO":"N","TEMCONTEUDO":"N","LINK":"https://x"}}}
            """);
        await using SankhyaClient cliente = _fake.CreateClient(configure: o => o.MaxRetries = 0);

        // A descrição já existe na lista: recusa antes de gravar.
        await Assert.ThrowsAsync<SankhyaException>(() => cliente.Attachments.AddLinkAsync(SankhyaAttachmentTarget.ServiceOrder(9), "https://x", "Manual"));
        Assert.Empty(Calls("Attach.save"));
    }

    [Fact]
    public async Task Baixar_e_remover_da_aba_Anexos()
    {
        _fake.WithJson("Attach.load", AnexoDaNota).WithJson("AnexosSP.carregaAnexo", """{"chaveAnexo":{"valor":"MGE_K"}}""")
             .WithFileDownload("MGE_K", "abc"u8.ToArray(), "application/pdf").WithJson("Attach.remove");
        await using SankhyaClient cliente = _fake.CreateClient();
        SankhyaAttachment a = Assert.Single(await cliente.Attachments.ListAsync(SankhyaAttachmentTarget.Note(123)));

        await using (SankhyaAttachmentFile f = await cliente.Attachments.DownloadAsync(a))
        {
            using var ms = new MemoryStream();
            await f.Content.CopyToAsync(ms);
            Assert.Equal(("ação.pdf", "application/pdf", "abc"), (f.FileName, f.ContentType, Encoding.UTF8.GetString(ms.ToArray())));
        }

        JsonElement pk = Json(Calls("AnexosSP.carregaAnexo").Single()).GetProperty("requestBody").GetProperty("attach").GetProperty("pk");
        Assert.Equal("Comprovação", pk.GetProperty("DESCRICAO").GetProperty("$").GetString());

        await cliente.Attachments.RemoveAsync(a);
        JsonElement anexo = Json(Calls("Attach.remove").Single()).GetProperty("requestBody").GetProperty("anexo");
        Assert.Equal(("123", "N", "Comprovação"), (anexo.GetProperty("codata").GetString(), anexo.GetProperty("tipo").GetString(), anexo.GetProperty("descricao").GetString()));
    }

    [Fact]
    public async Task Clipe_lista_pelo_PKREGISTRO()
    {
        _fake.WithJson("CRUDServiceProvider.loadRecords", AnexosDoClipe);
        await using SankhyaClient cliente = _fake.CreateClient();

        var lista = await cliente.Attachments.ListAsync(SankhyaAttachmentTarget.NoteItem(10, 2));

        Assert.Equal(2, lista.Count);
        Assert.Equal((82254L, "olá.txt", true, "abc"), (lista[0].Id, lista[0].FileName, lista[0].HasContent, lista[0].FileKey));
        Assert.Equal(("https://x", false), (lista[1].Link, lista[1].HasContent));
        JsonElement ds = Json(Calls("CRUDServiceProvider.loadRecords").Single()).GetProperty("requestBody").GetProperty("dataSet");
        Assert.Equal("AnexoSistema", ds.GetProperty("rootEntity").GetString());
        Assert.Equal("10_2_ItemNota", ds.GetProperty("criteria").GetProperty("parameter")[0].GetProperty("$").GetString());
    }

    [Fact]
    public async Task Arquivo_no_clipe_sobe_com_fitem_e_a_chave_da_tela()
    {
        _fake.WithSessionUpload().WithQuery("""[{"name":"VIVA","order":1}]""", "[[1]]")
             .WithJson("AnexoSistemaSP.salvar", """{"chave":{"valor":"82254"}}""").WithJson("CRUDServiceProvider.loadRecords", AnexosDoClipe);
        await using SankhyaClient cliente = _fake.CreateClient();

        SankhyaAttachment a = await cliente.Attachments.AddFileAsync(SankhyaAttachmentTarget.NoteItem(10, 2), "olá.txt", "x"u8.ToArray(), "Laudo");

        Assert.Equal(82254L, a.Id);
        var upload = _fake.AllCalls.Single(c => c.RequestMessage!.Path == "/mge/sessionUpload.mge").RequestMessage!;
        Assert.Equal(("ANEXO_SISTEMA_ItemNota_10_2", "S"), (upload.Query!["sessionkey"].Single(), upload.Query["fitem"].Single()));
        Assert.True(Contem(upload.BodyAsBytes!, Encoding.Latin1.GetBytes("filename=\"olá.txt\"")), "nome do arquivo em ISO-8859-1");
        JsonElement p = Json(Calls("AnexoSistemaSP.salvar").Single()).GetProperty("requestBody").GetProperty("params");
        Assert.Equal(("10_2", "ItemNota", 1, "ANEXO_SISTEMA_ItemNota_10_2", "olá.txt", "Laudo"),
                     (p.GetProperty("pkEntity").GetString(), p.GetProperty("nameEntity").GetString(), p.GetProperty("fileSelect").GetInt32(),
                      p.GetProperty("keySession").GetString(), p.GetProperty("nameAttach").GetString(), p.GetProperty("description").GetString()));
    }

    [Fact]
    public async Task Baixar_e_excluir_no_clipe_mandam_o_anexo()
    {
        _fake.WithJson("CRUDServiceProvider.loadRecords", AnexosDoClipe).WithJson("AnexoSistemaSP.baixar", """{"chave":{"valor":"ARQ_K"}}""")
             .WithFileDownload("ARQ_K", "x"u8.ToArray()).WithJson("AnexoSistemaSP.excluir");
        await using SankhyaClient cliente = _fake.CreateClient();
        SankhyaAttachment a = (await cliente.Attachments.ListAsync(SankhyaAttachmentTarget.NoteItem(10, 2)))[0];

        await using (await cliente.Attachments.DownloadAsync(a)) { }
        await cliente.Attachments.RemoveAsync(a);

        foreach ((string servico, string nome) in new[] { ("AnexoSistemaSP.baixar", "paramsDown"), ("AnexoSistemaSP.excluir", "paramsDelete") })
        {
            JsonElement p = Json(Calls(servico).Single()).GetProperty("requestBody").GetProperty(nome);
            Assert.Equal(("82254", "10_2", "ItemNota", "olá.txt", "abc"),
                         (p.GetProperty("nuAttach").GetString(), p.GetProperty("pkEntity").GetString(), p.GetProperty("nameEntity").GetString(),
                          p.GetProperty("nameAttach").GetString(), p.GetProperty("keyAttach").GetString()));
        }
    }

    [Fact]
    public async Task Link_nao_tem_arquivo_para_baixar()
    {
        _fake.WithJson("CRUDServiceProvider.loadRecords", AnexosDoClipe);
        await using SankhyaClient cliente = _fake.CreateClient();
        SankhyaAttachment link = (await cliente.Attachments.ListAsync(SankhyaAttachmentTarget.NoteItem(10, 2)))[1];

        await Assert.ThrowsAsync<InvalidOperationException>(() => cliente.Attachments.DownloadAsync(link));
    }

    private static bool Contem(byte[] corpo, byte[] trecho) => corpo.AsSpan().IndexOf(trecho) >= 0;
}
