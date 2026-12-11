using SankhyaAPI.Client.Sql;

namespace SankhyaAPI.Client.Dictionary;

/// <summary>Tabela do dicionário de dados (<c>TDDTAB</c>).</summary>
/// <param name="IsAdditional">Tabela adicional (criada no Construtor de Telas, prefixo <c>AD_</c>).</param>
public sealed record SankhyaTableInfo(string Name, string? Description, bool IsAdditional);

/// <summary>Entidade (instância) de uma tabela (<c>TDDINS</c>): é o nome usado no CRUD (<c>rootEntity</c>).</summary>
/// <param name="Name"><c>NOMEINSTANCIA</c>, por exemplo <c>CabecalhoNota</c>.</param>
/// <param name="IsRoot">Instância raiz da tabela (<c>RAIZ = 'S'</c>).</param>
/// <param name="ResourceId">Tela da instância, quando há.</param>
public sealed record SankhyaEntityInfo(string Name, string? Description, bool IsRoot, string? ResourceId);

/// <summary>Campo do dicionário (<c>TDDCAM</c>).</summary>
/// <param name="Number"><c>NUCAMPO</c>.</param>
/// <param name="Type"><c>TIPCAMPO</c>: <c>S</c> texto, <c>I</c> inteiro, <c>F</c> decimal, <c>D</c> data, <c>H</c> data e hora, <c>T</c> hora, <c>C</c> texto longo, <c>B</c> binário.</param>
/// <param name="Size"><c>TAMANHO</c>, quando há.</param>
/// <param name="IsCalculated">Campo calculado (não existe no banco).</param>
/// <param name="IsAdditional">Campo adicional (<c>AD_</c>).</param>
/// <param name="HasOptions">Tem lista de opções (<c>TDDOPC</c>), lida por <see cref="ISankhyaDictionary.GetOptionsAsync"/>.</param>
public sealed record SankhyaFieldInfo(
    long Number,
    string Name,
    string? Description,
    string? Type,
    int? Size,
    bool IsCalculated,
    bool IsAdditional,
    bool HasOptions);

/// <summary>Tabela com as entidades e os campos do dicionário.</summary>
public sealed record SankhyaTableDescription(
    SankhyaTableInfo Table,
    IReadOnlyList<SankhyaEntityInfo> Entities,
    IReadOnlyList<SankhyaFieldInfo> Fields);

/// <summary>Opção de lista de um campo (<c>TDDOPC</c>).</summary>
/// <param name="Value">Valor gravado no banco.</param>
/// <param name="Label">Texto mostrado na tela.</param>
public sealed record SankhyaFieldOption(string Value, string? Label, bool IsDefault);

/// <summary>
/// Dicionário de dados do Sankhya (<c>TDDTAB</c>, <c>TDDINS</c>, <c>TDDCAM</c>, <c>TDDOPC</c>), lido pelo executeQuery:
/// que tabelas existem, o nome da entidade de cada uma, os campos e o significado dos valores de lista.
/// </summary>
public interface ISankhyaDictionary
{
    /// <summary>Tabelas cujo nome ou descrição contém <paramref name="term"/>.</summary>
    Task<IReadOnlyList<SankhyaTableInfo>> SearchTablesAsync(string term, int maxRows = 50, CancellationToken cancellationToken = default);

    /// <summary>Tabela, entidades e campos, ou <c>null</c> se a tabela não está no dicionário.</summary>
    Task<SankhyaTableDescription?> GetTableAsync(string tableName, CancellationToken cancellationToken = default);

    /// <summary>Opções de lista do campo (valor gravado → texto), na ordem da tela.</summary>
    Task<IReadOnlyList<SankhyaFieldOption>> GetOptionsAsync(string tableName, string fieldName, CancellationToken cancellationToken = default);
}

internal sealed class SankhyaDictionary(ISankhyaSql sql) : ISankhyaDictionary
{
    public async Task<IReadOnlyList<SankhyaTableInfo>> SearchTablesAsync(string term, int maxRows = 50, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(term);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        string like = "%" + term.Trim().ToUpperInvariant() + "%";
        List<Dictionary<string, object?>> rows = await sql.QueryAsDictionaryAsync(
            $"SELECT NOMETAB, DESCRTAB, ADICIONAL FROM TDDTAB WHERE UPPER(NOMETAB) LIKE {like} OR UPPER(DESCRTAB) LIKE {like} ORDER BY NOMETAB",
            cancellationToken);
        return rows.Take(maxRows).Select(r => new SankhyaTableInfo(Text(r, "NOMETAB")!, Text(r, "DESCRTAB"), Text(r, "ADICIONAL") == "S")).ToList();
    }

    public async Task<SankhyaTableDescription?> GetTableAsync(string tableName, CancellationToken cancellationToken = default)
    {
        string name = Normalize(tableName);
        List<Dictionary<string, object?>> table = await sql.QueryAsDictionaryAsync(
            $"SELECT NOMETAB, DESCRTAB, ADICIONAL FROM TDDTAB WHERE NOMETAB = {name}", cancellationToken);
        if (table.Count == 0) return null;

        List<Dictionary<string, object?>> entities = await sql.QueryAsDictionaryAsync(
            $"SELECT NOMEINSTANCIA, DESCRINSTANCIA, RAIZ, RESOURCEID FROM TDDINS WHERE NOMETAB = {name} ORDER BY NUINSTANCIA",
            cancellationToken);
        List<Dictionary<string, object?>> fields = await sql.QueryAsDictionaryAsync(
            $"""
             SELECT C.NUCAMPO, C.NOMECAMPO, C.DESCRCAMPO, C.TIPCAMPO, C.TAMANHO, C.CALCULADO, C.ADICIONAL,
                    CASE WHEN EXISTS (SELECT 1 FROM TDDOPC O WHERE O.NUCAMPO = C.NUCAMPO) THEN 'S' ELSE 'N' END AS TEMOPCOES
             FROM TDDCAM C WHERE C.NOMETAB = {name} ORDER BY C.ORDEM, C.NOMECAMPO
             """,
            cancellationToken);

        return new SankhyaTableDescription(
            new SankhyaTableInfo(Text(table[0], "NOMETAB")!, Text(table[0], "DESCRTAB"), Text(table[0], "ADICIONAL") == "S"),
            entities.Select(e => new SankhyaEntityInfo(
                Text(e, "NOMEINSTANCIA")!, Text(e, "DESCRINSTANCIA"), Text(e, "RAIZ") == "S", Text(e, "RESOURCEID") is { Length: > 0 } r ? r : null)).ToList(),
            fields.Select(f => new SankhyaFieldInfo(
                Convert.ToInt64(f["NUCAMPO"], System.Globalization.CultureInfo.InvariantCulture),
                Text(f, "NOMECAMPO")!,
                Text(f, "DESCRCAMPO"),
                Text(f, "TIPCAMPO"),
                f.GetValueOrDefault("TAMANHO") is { } size and not "" ? Convert.ToInt32(size, System.Globalization.CultureInfo.InvariantCulture) : null,
                Text(f, "CALCULADO") == "S",
                Text(f, "ADICIONAL") == "S",
                Text(f, "TEMOPCOES") == "S")).ToList());
    }

    public async Task<IReadOnlyList<SankhyaFieldOption>> GetOptionsAsync(string tableName, string fieldName, CancellationToken cancellationToken = default)
    {
        string table = Normalize(tableName);
        string field = Normalize(fieldName);
        List<Dictionary<string, object?>> rows = await sql.QueryAsDictionaryAsync(
            $"""
             SELECT O.VALOR, O.OPCAO, O.PADRAO FROM TDDOPC O JOIN TDDCAM C ON C.NUCAMPO = O.NUCAMPO
             WHERE C.NOMETAB = {table} AND C.NOMECAMPO = {field} ORDER BY O.ORDEM, O.VALOR
             """,
            cancellationToken);
        return rows.Select(r => new SankhyaFieldOption(Text(r, "VALOR") ?? "", Text(r, "OPCAO"), Text(r, "PADRAO") == "S")).ToList();
    }

    private static string Normalize(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name.Trim().ToUpperInvariant();
    }

    private static string? Text(Dictionary<string, object?> row, string column) =>
        row.GetValueOrDefault(column) switch
        {
            null => null,
            IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
            var v => v.ToString()
        };
}
