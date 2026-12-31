using SankhyaAPI.Client.Tests.Support;

namespace SankhyaAPI.Client.Tests.Unit;

/// <summary>
/// Consulta fluente e StreamAsync (#27), atributos do loadRecords (#28) e SQL cru seguro e paginado (#29).
/// </summary>
public class ConsultasFakeTests : IDisposable
{
    private const string Load = "CRUDServiceProvider.loadRecords";
    private const string Query = "DbExplorerSP.executeQuery";
    private const string Metadata = """[{"name":"CODUSU","description":"CODUSU","order":1,"userType":"I"}]""";

    private readonly SankhyaFakeServer _fake = new();

    public void Dispose() => _fake.Dispose();

    private ISankhyaRepository<Usuario> Usuarios() => _fake.CreateClient().Repository<Usuario>();

    private string Corpo(string servico) => _fake.Calls(servico).Single().RequestMessage!.Body!;

    [Fact]
    public async Task Query_combina_filtros_infere_tipos_e_ordena_pela_coluna_mapeada()
    {
        _fake.WithEntities(Load, ["0", "SUP"]);

        await Usuarios().Query()
                        .Where("this.NOMEUSU LIKE ?", "S%")
                        .Where("this.CODUSU BETWEEN ? AND ? AND this.DTCAD > ?", 0, 10L, new DateOnly(2026, 1, 2))
                        .OrderByDescending(x => x.CodUsu)
                        .ToListAsync();

        string body = Corpo(Load);
        Assert.Contains("<expression>(this.NOMEUSU LIKE ?) AND (this.CODUSU BETWEEN ? AND ? AND this.DTCAD &gt; ?)</expression>", body);
        Assert.Contains("<parameter type=\"S\">S%</parameter><parameter type=\"I\">0</parameter><parameter type=\"I\">10</parameter><parameter type=\"D\">02/01/2026</parameter>", body);
        Assert.Contains("orderByExpression=\"this.CODUSU DESC\"", body);
    }

    [Fact]
    public void Query_recusa_quantidade_de_valores_diferente_dos_pontos_de_interrogacao()
    {
        Assert.Throws<ArgumentException>(() => Usuarios().Query().Where("this.CODUSU = ? AND this.NOMEUSU = ?", 1));
        _ = Usuarios().Query().Where("this.NOMEUSU <> 'Quem?' AND this.CODUSU = ?", 1);
    }

    [Fact]
    public async Task Query_envia_os_atributos_do_loadRecords()
    {
        _fake.WithEntities(Load, ["0", "SUP"]);

        await Usuarios().Query().ModifiedSince(new DateTime(2026, 4, 16, 12, 59, 59)).IgnoreCalculatedFields().FileBasedPagination().ToListAsync();

        string body = Corpo(Load);
        Assert.Contains("modifiedSince=\"2026-04-16T12:59:59\"", body);
        Assert.Contains("ignoreCalculatedFields=\"true\"", body);
        Assert.Contains("useFileBasedPagination=\"true\"", body);
    }

    [Fact]
    public async Task StreamAsync_percorre_as_paginas_ate_hasMoreResult_falso()
    {
        _fake.WithPage(0, true, ["1", "A"], ["2", "B"]);
        _fake.WithPage(1, true, ["3", "C"]);
        _fake.WithPage(2, false, ["4", "D"]);

        var codigos = new List<int>();
        await foreach (Usuario u in Usuarios().Query().OrderBy(x => x.CodUsu).StreamAsync())
            codigos.Add(u.CodUsu.Value);

        Assert.Equal([1, 2, 3, 4], codigos);
        Assert.Equal(3, _fake.Calls(Load).Count);
    }

    private List<string> Corpos() => _fake.Calls(Load).Select(c => c.RequestMessage!.Body!).ToList();

    [Fact]
    public async Task StreamAsync_le_pela_chave_a_partir_do_ultimo_registro()
    {
        _fake.WithPage(0, true, ["1", "A"], ["2", "B"]);
        _fake.WithPage(1, false, ["3", "C"]);

        await foreach (Usuario _ in Usuarios().Query().Where("this.NOMEUSU LIKE ? OR this.CODUSU = ?", "S%", 7).StreamAsync()) { }

        List<string> corpos = Corpos();
        Assert.Equal(2, corpos.Count);
        Assert.All(corpos, c => Assert.Contains("disableRowsLimit=\"false\"", c));
        Assert.All(corpos, c => Assert.DoesNotContain("offsetPage", c));
        Assert.All(corpos, c => Assert.Contains("orderByExpression=\"this.CODUSU\"", c));
        Assert.Contains("<expression>(this.NOMEUSU LIKE ? OR this.CODUSU = ?)</expression>", corpos[0]);
        Assert.Contains("<expression>((this.NOMEUSU LIKE ? OR this.CODUSU = ?)) AND ((this.CODUSU &gt; ?))</expression>", corpos[1]);
        Assert.Contains("<parameter type=\"S\">S%</parameter><parameter type=\"I\">7</parameter><parameter type=\"I\">2</parameter>", corpos[1]);
    }

    [Fact]
    public async Task StreamAsync_com_chave_composta_respeita_a_direcao_e_completa_a_ordenacao()
    {
        _fake.WithPage(0, true, ["500", "1", "2"], ["500", "2", "2"]);
        _fake.WithPage(1, false, ["499", "1", "2"]);

        var lidos = new List<(long, int)>();
        await foreach (ItemNota i in _fake.CreateClient().Repository<ItemNota>().Query().OrderByDescending(x => x.NuNota).StreamAsync())
            lidos.Add((i.NuNota.Value, i.Sequencia.Value));

        Assert.Equal([(500, 1), (500, 2), (499, 1)], lidos);
        string corpo = Corpos()[1];
        Assert.Contains("orderByExpression=\"this.NUNOTA DESC, this.SEQUENCIA\"", corpo);
        Assert.Contains("(1 = 1) AND ((this.NUNOTA &lt; ?) OR (this.NUNOTA = ? AND this.SEQUENCIA &gt; ?))", corpo);
        Assert.Contains("<parameter type=\"I\">500</parameter><parameter type=\"I\">500</parameter><parameter type=\"I\">2</parameter>", corpo);
    }

    [Fact]
    public async Task StreamAsync_ordenado_por_outro_campo_pagina_por_offsetPage()
    {
        _fake.WithPage(0, true, ["2", "A"]);
        _fake.WithPage(1, false, ["1", "B"]);

        var codigos = new List<int>();
        await foreach (Usuario u in Usuarios().Query().OrderBy(x => x.NomeUsu).StreamAsync()) codigos.Add(u.CodUsu.Value);

        Assert.Equal([2, 1], codigos);
        Assert.All(Corpos(), c => Assert.Contains("offsetPage=", c));
    }

    [Fact]
    public async Task StreamAsync_com_chave_que_se_repete_segue_por_offsetPage_sem_perder_registros()
    {
        _fake.WithPage(0, true, ["1", "A"], ["1", "B"]);
        _fake.WithPage(1, false, ["2", "C"]);

        var nomes = new List<string>();
        await foreach (Usuario u in Usuarios().Query().StreamAsync()) nomes.Add(u.NomeUsu.Value!);

        Assert.Equal(["A", "B", "C"], nomes);
        Assert.Contains("offsetPage=\"0\"", Corpos()[1]);
    }

    [Fact]
    public async Task GetAsync_busca_pela_chave_composta()
    {
        _fake.WithEntities(Load, ["500", "3", "2"]);

        ItemNota? item = await _fake.CreateClient().Repository<ItemNota>().GetAsync([500L, 3]);

        Assert.Equal(3, item!.Sequencia.Value);
        string body = Corpo(Load);
        Assert.Contains("<expression>this.NUNOTA = ? AND this.SEQUENCIA = ?</expression>", body);
        Assert.Contains("<parameter type=\"I\">500</parameter><parameter type=\"I\">3</parameter>", body);
    }

    [Fact]
    public void SankhyaSql_escapa_e_formata_cada_valor_pelo_tipo()
    {
        string nome = "x' OR '1'='1'; DROP TABLE TGFPAR; --";
        SankhyaSql sql = $"SELECT * FROM TGFPAR WHERE NOMEPARC = {nome} AND CODCID IN {new[] { 1, 2 }} AND DTCAD >= {new DateOnly(2026, 1, 2)} AND ATIVO = {true} AND VALOR > {1234.5m} AND OBS = {(string?)null}";

        Assert.Equal(
            "SELECT * FROM TGFPAR WHERE NOMEPARC = 'x'' OR ''1''=''1''; DROP TABLE TGFPAR; --' AND CODCID IN (1, 2) AND DTCAD >= CONVERT(DATE, '2026-01-02', 23) AND ATIVO = 'S' AND VALOR > 1234.5 AND OBS = NULL",
            sql.ToString());
        Assert.Equal("TO_DATE('2026-01-02 10:30:00', 'YYYY-MM-DD HH24:MI:SS')", SankhyaSql.Format(new DateTime(2026, 1, 2, 10, 30, 0), SqlDialect.Oracle));
        Assert.Throws<ArgumentException>(() => SankhyaSql.Format(new object(), SqlDialect.SqlServer));
        Assert.Throws<ArgumentException>(() => SankhyaSql.Format("a\0b", SqlDialect.SqlServer));
    }

    [Fact]
    public async Task QueryAsync_envia_o_SQL_renderizado()
    {
        _fake.WithQuery(Metadata, "[[0]]");
        string nome = "O'Brien";

        await _fake.CreateClient().Sql.QueryRawAsync<UsuarioLinha>($"SELECT CODUSU FROM TSIUSU WHERE NOMEUSU = {nome}");

        string sql = System.Text.Json.JsonDocument.Parse(Corpo(Query)).RootElement.GetProperty("requestBody").GetProperty("sql").GetString()!;
        Assert.Equal("SELECT CODUSU FROM TSIUSU WHERE NOMEUSU = 'O''Brien'", sql);
    }

    [Fact]
    public async Task QueryTopAsync_pede_uma_linha_a_mais_para_saber_se_ha_outras()
    {
        _fake.WithQuery(Metadata, "[[1],[2],[3]]");

        SankhyaRows<UsuarioLinha> rows = await _fake.CreateClient().Sql.QueryTopAsync<UsuarioLinha>("SELECT CODUSU FROM TSIUSU", 2);

        Assert.Contains("\"maxRows\":\"3\"", Corpo(Query));
        Assert.Equal(2, rows.Items.Count);
        Assert.True(rows.HasMore);
    }

    [Fact]
    public async Task QueryPagedAsync_pagina_com_OFFSET_FETCH_ate_vir_menos_que_a_pagina()
    {
        _fake.WithQueryWhen("OFFSET 0 ROWS FETCH NEXT 2 ROWS ONLY", Metadata, "[[1],[2]]");
        _fake.WithQueryWhen("OFFSET 2 ROWS FETCH NEXT 2 ROWS ONLY", Metadata, "[[3]]");

        var codigos = new List<int?>();
        await foreach (UsuarioLinha l in _fake.CreateClient().Sql.QueryPagedAsync<UsuarioLinha>("SELECT CODUSU FROM TSIUSU", "CODUSU", 2))
            codigos.Add(l.CodUsu);

        Assert.Equal([1, 2, 3], codigos);
        Assert.Contains("SELECT * FROM (SELECT CODUSU FROM TSIUSU) q ORDER BY CODUSU OFFSET 0 ROWS", _fake.Calls(Query)[0].RequestMessage!.Body);
    }

    // #52: o mapa de linha não tem chave; um modelo com [Key] (entidade do CRUD) também serve de linha.
    private const string MetadataUsuario = """[{"name":"CODUSU","order":1,"userType":"I"},{"name":"NOMEUSU","order":2,"userType":"S"}]""";

    [Fact]
    public async Task QueryRawAsync_mapeia_modelo_com_Key()
    {
        _fake.WithQuery(MetadataUsuario, """[[10,"SUP"]]""");

        List<Usuario> linhas = await _fake.CreateClient().Sql.QueryRawAsync<Usuario>("SELECT CODUSU, NOMEUSU FROM TSIUSU");

        Usuario linha = Assert.Single(linhas);
        Assert.Equal(10, linha.CodUsu.Value);
        Assert.Equal("SUP", linha.NomeUsu.Value);
    }

    [Fact]
    public async Task QueryTopAsync_mapeia_modelo_com_Key()
    {
        _fake.WithQuery(MetadataUsuario, """[[10,"SUP"],[11,"OUTRO"]]""");

        SankhyaRows<Usuario> rows = await _fake.CreateClient().Sql.QueryTopAsync<Usuario>("SELECT CODUSU, NOMEUSU FROM TSIUSU", 1);

        Assert.Equal(10, Assert.Single(rows.Items).CodUsu.Value);
        Assert.True(rows.HasMore);
    }

    [Fact]
    public async Task QueryPagedAsync_mapeia_modelo_com_chave_auto_enumerada()
    {
        _fake.WithQuery("""[{"name":"CODPROD","order":1,"userType":"I"},{"name":"DESCRPROD","order":2,"userType":"S"}]""", """[[10,"PARAFUSO"]]""");

        var produtos = new List<Produto>();
        await foreach (Produto p in _fake.CreateClient().Sql.QueryPagedAsync<Produto>("SELECT CODPROD, DESCRPROD FROM TGFPRO", "CODPROD", 5))
            produtos.Add(p);

        Produto produto = Assert.Single(produtos);
        Assert.Equal(10L, produto.CodProd.Value);
        Assert.Equal("PARAFUSO", produto.DescrProd.Value);
    }

    [Theory]
    [InlineData("SELECT CODUSU FROM TSIUSU ORDER BY CODUSU", true)]
    [InlineData("SELECT * FROM (SELECT TOP 5 CODUSU FROM TSIUSU ORDER BY CODUSU) x", false)]
    [InlineData("SELECT 'ORDER BY' AS X FROM TSIUSU", false)]
    [InlineData("SELECT XORDER BY_ FROM T", false)]
    public void Detecta_ORDER_BY_fora_de_parenteses_e_literais(string sql, bool esperado)
    {
        Assert.Equal(esperado, SankhyaSqlClient.HasTopLevelOrderBy(sql));
    }

    [Fact]
    public async Task QueryPagedAsync_recusa_SQL_com_ORDER_BY_proprio()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (UsuarioLinha _ in _fake.CreateClient().Sql.QueryPagedAsync<UsuarioLinha>("SELECT CODUSU FROM TSIUSU ORDER BY CODUSU", "CODUSU")) { }
        });
        Assert.Empty(_fake.Calls(Query));
    }
}
