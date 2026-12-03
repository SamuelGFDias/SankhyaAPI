using SankhyaAPI.Client.Tests.Support;

namespace SankhyaAPI.Client.Tests.Unit;

/// <summary>
/// Comportamento do próprio <see cref="SankhyaFakeServer"/>, que os consumidores usam nos testes deles.
/// </summary>
public class FakeServerTests : IDisposable
{
    private const string Load = "CRUDServiceProvider.loadRecords";
    private readonly SankhyaFakeServer _fake = new();

    public void Dispose() => _fake.Dispose();

    [Fact]
    public async Task WithLoginSequence_entrega_um_id_por_login_mesmo_com_logins_em_paralelo()
    {
        string[] ids = Enumerable.Range(1, 12).Select(i => $"S{i}").ToArray();
        _fake.WithLoginSequence(ids).WithEntities(Load, ["0", "SUP"]);
        await using SankhyaClient cliente = _fake.CreateClient(SessionMode.PerOperation);

        await Task.WhenAll(Enumerable.Range(0, ids.Length).Select(_ => cliente.Repository<Usuario>("Usuario").FindAsync("1 = 1")));

        var cookies = _fake.Calls(Load).Select(c => c.RequestMessage!.Headers!["Cookie"].Single()).ToList();
        Assert.Equal(ids.Length, cookies.Distinct().Count());
    }

    [Fact]
    public async Task WithLoginSequence_repete_o_ultimo_id_depois_do_fim()
    {
        _fake.WithLoginSequence("S1", "S2").WithEntities(Load, ["0", "SUP"]);
        await using SankhyaClient cliente = _fake.CreateClient(SessionMode.PerOperation);

        for (int i = 0; i < 3; i++) await cliente.Repository<Usuario>("Usuario").FindAsync("1 = 1");

        Assert.Equal(["JSESSIONID=S1", "JSESSIONID=S2", "JSESSIONID=S2"],
            _fake.Calls(Load).Select(c => c.RequestMessage!.Headers!["Cookie"].Single()));
    }

    [Fact]
    public async Task WithDelay_com_linhas_responde_os_registros_depois_do_atraso()
    {
        _fake.WithDelay(Load, TimeSpan.FromMilliseconds(50), ["0", "SUP"]);
        await using SankhyaClient cliente = _fake.CreateClient(SessionMode.PerOperation);

        var usuarios = await cliente.Repository<Usuario>("Usuario").FindAsync("1 = 1");

        Assert.Single(usuarios);
    }
}
