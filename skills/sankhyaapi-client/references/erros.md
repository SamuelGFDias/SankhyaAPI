# Erros

Toda falha do Sankhya ou do transporte chega como `SankhyaException` (namespace `SankhyaAPI.Client.Exceptions`), com:

- `Kind` (`SankhyaErrorKind`): a categoria. **Trate por ela, nunca pelo texto.**
- `SuggestedHttpStatus`: o status para devolver na API do usuário. Nunca é 500 para erro conhecido.
- `Message`: a mensagem do servidor, limpa. Em `BusinessRule`, é o texto escrito pela regra, pronto para mostrar ao usuário final.
- `TsErrorCode`, `Field` (campo envolvido, quando o servidor diz), `Status` e `ServiceName`.
- `ToProblem()`: um `SankhyaProblem` no formato de ProblemDetails (RFC 9457).

| `Kind` | Exemplo real | HTTP | O que fazer |
|---|---|---|---|
| `AuthenticationFailed` | "Usuário/Senha inválido." (`CORE_E01434`/`CORE_E01428`) | 401 | conferir a credencial; não repetir |
| `SessionExpired` | status 3 depois da repetição automática | 401 | o pacote já renovou uma vez; investigar o servidor |
| `Concurrency` | "situação de concorrência" (mesma sessão em paralelo) | 409 | procurar sessão explícita usada em paralelo; repetir depois |
| `InvalidRequest` | campo/entidade/relacionamento inexistente, sintaxe, DML no executeQuery, serviço inexistente | 400 | erro de código ou de mapa: corrigir, não repetir |
| `QueryFailed` | "Erro de divisão por zero." | 400 | corrigir o SQL |
| `InvalidValue` | "Erro de conversão...", "largura acima do limite" (`Field`), "Empresa não encontrada", "TOP não encontrada.", "Data truncation", "Produto não existe: PK[...]" ao gravar | 422 | corrigir o dado (o `Field` diz qual campo, quando vem) |
| `DuplicateKey` | "Violação da restrição PRIMARY KEY..." | 409 | o registro já existe: buscar ou atualizar |
| `ConstraintViolation` | FOREIGN KEY (`Field`), CHECK, NULL em coluna obrigatória | 409 | corrigir a referência ou o campo obrigatório |
| `BusinessRule` | **trigger** (RAISERROR / RAISE_APPLICATION_ERROR, ex.: "Ano inferior ao limite permitido..."), regra do item ("Não é possível inserir quantidade ímpar para o produto"), validação do Sankhya ("O preenchimento do endereço do contato é obrigatório.") | 422 | mostrar a mensagem ao usuário final; não repetir |
| `NotFound` | update de chave inexistente, "X não existe: PK[...]" | 404 | conferir a chave (`GetAsync` devolve `null`, não lança) |
| `ResultTruncated` | executeQuery acima de 5000 linhas | 422 | usar `QueryPagedAsync` ou filtrar mais |
| `NotConfigured` | `ModifiedSince` sem LOGTABOPER (`CORE_E07537`) | 501 | habilitar o parâmetro no Sankhya ou não usar o recurso |
| `Timeout` / `Unavailable` | tempo esgotado / HTTP 5xx, conexão, resposta ilegível | 504 / 503 | timeout: **não repetir escrita sem conferir se gravou** (a requisição segue no servidor); 5xx: leituras já foram repetidas pelo pacote |
| `Unknown` | sem categoria reconhecida, ou recusa sem mensagem (como incluir item de nota pelo CRUD) | 502 | ver campos obrigatórios no dicionário ([`setup.md`](setup.md)) |

Subclasses para `catch`: `SankhyaAuthenticationException`, `SankhyaSessionExpiredException`, `SankhyaBusinessRuleException`, `SankhyaNotFoundException`, `SankhyaTruncatedResultException` e `SankhyaTransportException` (esta com `HttpStatus` e a exceção original em `InnerException`).

## Na API do usuário (minimal API / controller)

```csharp
try
{
    await pedidos.UpdateAsync(pedido, u => u.Set(x => x.Observacao));
    return Results.NoContent();
}
catch (SankhyaException ex)
{
    SankhyaProblem p = ex.ToProblem();
    return Results.Problem(detail: p.Detail, statusCode: p.Status, title: p.Title, type: p.Type);
}
```

`Detail` é a mensagem do servidor. Em erro técnico (restrição, SQL, valor inválido) ela pode citar nomes de tabela, coluna e restrição. Numa API exposta a terceiros, devolva o `Detail` só em `BusinessRule` e `NotFound` e registre o resto no log.

Filtro global, para não repetir o bloco:

```csharp
using Microsoft.AspNetCore.Diagnostics;
using SankhyaAPI.Client.Exceptions;

public sealed class SankhyaExceptionHandler(IProblemDetailsService problemDetails, ILogger<SankhyaExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        if (exception is not SankhyaException ex) return false;
        SankhyaProblem p = ex.ToProblem();
        bool mostrarDetalhe = ex.Kind is SankhyaErrorKind.BusinessRule or SankhyaErrorKind.NotFound;
        if (!mostrarDetalhe) logger.LogWarning(ex, "Sankhya recusou {Servico} ({Kind})", ex.ServiceName, ex.Kind);
        http.Response.StatusCode = p.Status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = { Status = p.Status, Title = p.Title, Type = p.Type, Detail = mostrarDetalhe ? p.Detail : null }
        });
    }
}

// Program.cs
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<SankhyaExceptionHandler>();
app.UseExceptionHandler();
```

`ArgumentException` (uso errado, como chave 0 num update) não é `SankhyaException` e vira 500: valide a entrada na rota (`{id:long:min(1)}`).

## Regras de negócio no banco (triggers)

Clientes Sankhya costumam guardar regras em trigger. Toda recusa de saveRecord ou removeRecord que não é um erro técnico reconhecido vira `SankhyaBusinessRuleException`, e a mensagem chega limpa:
- sem o prefixo `SQL-50001` do RAISERROR;
- sem a frase "A transação foi encerrada no gatilho" do SQL Server;
- sem o código `ORA-20xxx` e a pilha `ORA-06512` do Oracle.

```csharp
catch (SankhyaBusinessRuleException ex)
{
    return Results.UnprocessableEntity(new { mensagem = ex.Message });   // texto da regra, para o usuário
}
```

## Fora da `SankhyaException`

- `FormatException`: valor do servidor que não converte. O valor fica só em `ex.Data["Valor"]`, porque pode ser dado pessoal: não logue sem pensar.
- `ArgumentException`/`ArgumentNullException`/`InvalidOperationException`: uso errado, detectado antes de chamar o servidor (chave, mapa, update sem campos, quantidade de `?`).
- `OperationCanceledException`: o `CancellationToken` foi cancelado.
- `OptionsValidationException`: configuração inválida, na subida.

## O que não é erro, mas deveria preocupar

O servidor aceita com `status="1"`:
- delete de chave inexistente em algumas entidades;
- data inválida;
- opção fora da lista;
- insert sem a chave numa tabela de chave simples, que o servidor numera sozinho.

Valide no domínio o que importa.
