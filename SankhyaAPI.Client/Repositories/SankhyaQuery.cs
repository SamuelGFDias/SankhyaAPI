using System.Globalization;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using SankhyaAPI.Client.Mapping;

namespace SankhyaAPI.Client.Repositories;

/// <summary>
/// Consulta de entidades pelo loadRecords, montada de forma fluente.
/// </summary>
/// <example>
/// <code>
/// await foreach (var item in itens.Query()
///                    .Where("this.NUNOTA = ? AND this.QTDNEG > ?", nota, 0m)
///                    .OrderBy(x => x.Sequencia)
///                    .StreamAsync(ct))
/// { ... }
/// </code>
/// </example>
public sealed class SankhyaQuery<T> where T : class, new()
{
    private readonly SankhyaRepository<T> _repository;
    private readonly List<string> _filters = [];
    private readonly List<Parameter> _parameters = [];
    private readonly List<(string Column, bool Descending)> _orderBy = [];

    /// <summary>Registros por página do <c>offsetPage</c> (fixo no Sankhya).</summary>
    private const int OffsetPageSize = 50;
    private readonly Dictionary<string, string> _attributes = new();

    internal SankhyaQuery(SankhyaRepository<T> repository) => _repository = repository;

    /// <summary>
    /// Filtro com <c>?</c> no lugar de cada valor; os valores vão como <c>&lt;parameter&gt;</c> (tipo inferido:
    /// texto, inteiro, decimal, data, data e hora, sim/não, enum). Várias chamadas se combinam com <c>AND</c>.
    /// </summary>
    public SankhyaQuery<T> Where(string expression, params object[] values)
    {
        int marks = CountMarks(expression);
        if (marks != values.Length)
            throw new ArgumentException($"A expressão tem {marks} '?' e foram passados {values.Length} valores.", nameof(values));

        _filters.Add(expression);
        _parameters.AddRange(values.Select(Parameter.From));
        return this;
    }

    /// <summary><c>?</c> fora de literais entre aspas simples.</summary>
    private static int CountMarks(string expression)
    {
        int count = 0;
        bool quoted = false;
        foreach (char c in expression)
        {
            if (c == '\'') quoted = !quoted;
            else if (c == '?' && !quoted) count++;
        }

        return count;
    }

    /// <summary>Ordena pela coluna mapeada da propriedade (não aceita texto livre).</summary>
    public SankhyaQuery<T> OrderBy<TProp>(Expression<Func<T, TProp>> property) => AddOrder(property, false);

    /// <summary>Ordena de forma decrescente pela coluna mapeada da propriedade.</summary>
    public SankhyaQuery<T> OrderByDescending<TProp>(Expression<Func<T, TProp>> property) => AddOrder(property, true);

    /// <summary>
    /// Só registros alterados desde a data (<c>modifiedSince</c>). Exige o parâmetro <c>LOGTABOPER</c> habilitado no
    /// Sankhya; sem ele, o servidor responde com erro <c>CORE_E07537</c>.
    /// </summary>
    public SankhyaQuery<T> ModifiedSince(DateTime since)
    {
        _attributes["modifiedSince"] = since.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return this;
    }

    /// <summary>Ignora campos calculados no servidor (<c>ignoreCalculatedFields</c>).</summary>
    public SankhyaQuery<T> IgnoreCalculatedFields()
    {
        _attributes["ignoreCalculatedFields"] = "true";
        return this;
    }

    /// <summary>
    /// Pede paginação em disco no servidor (<c>useFileBasedPagination</c>), indicada para volume muito grande. A
    /// resposta é a mesma; na homologação o atributo é aceito sem efeito observável.
    /// </summary>
    public SankhyaQuery<T> FileBasedPagination()
    {
        _attributes["useFileBasedPagination"] = "true";
        return this;
    }

    /// <summary>Todos os registros em memória, sem limite. Para volume grande, prefira <see cref="StreamAsync"/>.</summary>
    public async Task<List<T>> ToListAsync(CancellationToken cancellationToken = default) =>
        (await LoadAsync(null, cancellationToken)).Items;

    /// <summary>Uma página (até 50 registros), começando em 0.</summary>
    public async Task<SankhyaPage<T>> ToPageAsync(int page, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        (List<T> items, bool hasMore) = await LoadAsync(page, cancellationToken);
        return new SankhyaPage<T>(items, page, hasMore);
    }

    /// <summary>
    /// Percorre todos os registros em blocos, sem carregar tudo em memória. O resultado não é um retrato fixo se os
    /// dados mudarem durante a leitura.
    /// </summary>
    /// <remarks>
    /// Com chave de números inteiros no mapa e sem <c>OrderBy</c> (ou só por campos da chave), lê pela chave: cada
    /// chamada pede os registros depois do último lido e traz até 500, o corte do servidor. Nos demais casos, pagina
    /// de 50 em 50 (<c>offsetPage</c>); aí, use uma ordenação estável. A chave do mapa precisa ser a chave real da
    /// entidade: com chave incompleta, registros de mesma chave podem ficar de fora.
    /// </remarks>
    public async IAsyncEnumerable<T> StreamAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        List<(MemberMap Key, bool Descending)>? keys = KeyOrder();
        List<(string, bool)> orderBy = keys?.Select(k => (k.Key.Writes[0].Column, k.Descending)).ToList() ?? _orderBy;
        long read = 0;

        for (object[]? last = null; keys != null;)
        {
            (List<T> items, bool hasMore) = await LoadAfterAsync(keys, orderBy, last, cancellationToken);
            object[]? next = LastKey(keys, last, items);
            // Chave repetida ou vazia: a chave do mapa não identifica o registro. Segue por offsetPage de onde parou.
            if (next == null && items.Count > 0) break;

            foreach (T item in items) yield return item;
            if (!hasMore || items.Count == 0) yield break;
            read += items.Count;
            last = next;
        }

        int skip = (int)(read % OffsetPageSize);
        for (int page = (int)(read / OffsetPageSize);; page++, skip = 0)
        {
            (List<T> items, bool hasMore) = await LoadAsync(page, orderBy, cancellationToken);
            foreach (T item in items.Skip(skip)) yield return item;
            if (!hasMore || items.Count == 0) yield break;
        }
    }

    /// <summary>
    /// Chave na ordem da leitura (a do <c>OrderBy</c>, completada com o resto da chave), ou <c>null</c> quando não dá
    /// para ler pela chave: sem chave, chave que não é de inteiros (texto e data podem não voltar iguais ao valor do
    /// banco) ou ordenação por outro campo.
    /// </summary>
    private List<(MemberMap Key, bool Descending)>? KeyOrder()
    {
        IReadOnlyList<MemberMap> keys = _repository.Map.Keys;
        if (keys.Count == 0 || keys.Any(k => k.Set == null || k.Read?.Columns.Count != 1 || !IsInteger(k.Type))) return null;

        var order = new List<(MemberMap Key, bool Descending)>();
        foreach ((string column, bool descending) in _orderBy)
        {
            MemberMap? key = keys.FirstOrDefault(k => k.Writes[0].Column.Equals(column, StringComparison.OrdinalIgnoreCase));
            if (key == null) return null;
            if (order.All(o => o.Key != key)) order.Add((key, descending));
        }

        order.AddRange(keys.Where(k => order.All(o => o.Key != k)).Select(k => (k, false)).ToList());
        return order;
    }

    private static bool IsInteger(Type type)
    {
        if (type.IsGenericType) type = type.GetGenericArguments()[0]; // NullableState<T> ou Nullable<T>
        return type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte);
    }

    /// <summary>Chave do último registro, ou <c>null</c> se alguma vier vazia ou repetida (inclusive a anterior).</summary>
    private static object[]? LastKey(List<(MemberMap Key, bool Descending)> keys, object[]? previous, List<T> items)
    {
        foreach (T item in items)
        {
            object?[] current = keys.Select(k => k.Key.Value(item)).ToArray();
            if (current.Contains(null) || (previous != null && current.SequenceEqual(previous))) return null;
            previous = current!;
        }

        return previous;
    }

    /// <summary>
    /// Registros depois de <paramref name="last"/>, até o corte do servidor. Chave composta:
    /// <c>(A &gt; ?) OR (A = ? AND B &gt; ?)</c>.
    /// </summary>
    private Task<(List<T> Items, bool HasMore)> LoadAfterAsync(
        List<(MemberMap Key, bool Descending)> keys, List<(string, bool)> orderBy, object[]? last, CancellationToken cancellationToken)
    {
        string expression = FilterExpression();
        var parameters = new List<Parameter>(_parameters);
        if (last != null)
        {
            var alternatives = new List<string>();
            for (int i = 0; i < keys.Count; i++)
            {
                IEnumerable<string> equal = keys.Take(i).Select(k => $"this.{k.Key.Writes[0].Column} = ?");
                alternatives.Add("(" + string.Join(" AND ", equal.Append($"this.{keys[i].Key.Writes[0].Column} {(keys[i].Descending ? "<" : ">")} ?")) + ")");
                parameters.AddRange(last.Take(i + 1).Select(Parameter.From));
            }

            expression = $"({expression}) AND ({string.Join(" OR ", alternatives)})";
        }

        return _repository.LoadAsync(expression, parameters, OrderExpression(orderBy), null, Attributes(), cancellationToken, limited: true);
    }

    /// <summary>O primeiro registro (pela ordenação informada) ou <c>null</c>.</summary>
    public async Task<T?> FirstOrDefaultAsync(CancellationToken cancellationToken = default) =>
        (await LoadAsync(0, cancellationToken)).Items.FirstOrDefault();

    private SankhyaQuery<T> AddOrder<TProp>(Expression<Func<T, TProp>> property, bool descending)
    {
        string name = (property.Body is UnaryExpression { NodeType: ExpressionType.Convert, Operand: var operand } ? operand : property.Body) is MemberExpression { Member: var m }
                          ? m.Name
                          : throw new ArgumentException("Use um acesso simples a propriedade, como x => x.Campo.", nameof(property));
        MemberMap member = _repository.Map.Members.FirstOrDefault(x => x.Name == name)
                        ?? throw new ArgumentException($"A propriedade {typeof(T).Name}.{name} não está mapeada.", nameof(property));
        string column = member.Writes.FirstOrDefault()?.Column ?? member.Read?.Columns.FirstOrDefault()
                     ?? throw new ArgumentException($"A propriedade {typeof(T).Name}.{name} não tem coluna para ordenar.", nameof(property));

        _orderBy.Add((column, descending));
        return this;
    }

    private Task<(List<T> Items, bool HasMore)> LoadAsync(int? page, CancellationToken cancellationToken) =>
        LoadAsync(page, _orderBy, cancellationToken);

    private Task<(List<T> Items, bool HasMore)> LoadAsync(int? page, List<(string, bool)> orderBy, CancellationToken cancellationToken) =>
        _repository.LoadAsync(FilterExpression(), _parameters, OrderExpression(orderBy), page, Attributes(), cancellationToken);

    private string FilterExpression() => _filters.Count == 0 ? "1 = 1" : string.Join(" AND ", _filters.Select(f => $"({f})"));

    private static string? OrderExpression(List<(string Column, bool Descending)> orderBy) =>
        orderBy.Count == 0 ? null : string.Join(", ", orderBy.Select(o => o.Descending ? $"this.{o.Column} DESC" : $"this.{o.Column}"));

    private IEnumerable<XAttribute> Attributes() => _attributes.Select(a => new XAttribute(a.Key, a.Value));
}
