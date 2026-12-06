using System.Security.Cryptography;
using System.Text;
using Recorra.BuildingBlocks.Domain.SharedKernel;
using Recorra.BuildingBlocks.Api.Tenancy;
using Recorra.Subscriptions.Infra.Data.Idempotency;

namespace Recorra.Subscriptions.Api.Idempotency;

/// <summary>
/// Torna POSTs seguros para retentativa (padrão da Stripe): a mesma Idempotency-Key
/// com o mesmo corpo devolve a mesma resposta, sem executar a operação de novo.
/// </summary>
internal sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public const string HeaderName = "Idempotency-Key";
    public const string ReplayedHeaderName = "Idempotent-Replayed";
    private const int MaxKeyLength = 255;

    public async Task InvokeAsync(
        HttpContext context, IIdempotencyStore store, ICurrentTenant currentTenant, TimeProvider timeProvider)
    {
        // Só POST, e só quando o cliente pede.
        if (!HttpMethods.IsPost(context.Request.Method)
            || !context.Request.Headers.TryGetValue(HeaderName, out var headerValues))
        {
            await next(context);
            return;
        }

        var key = headerValues.ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength)
        {
            await WriteProblemAsync(context, StatusCodes.Status400BadRequest, "invalid_idempotency_key",
                $"O cabeçalho {HeaderName} deve ter entre 1 e {MaxKeyLength} caracteres.");
            return;
        }

        var tenantId = currentTenant.TenantId;
        var requestHash = await ComputeRequestHashAsync(context.Request, context.RequestAborted);

        var acquisition = await store.TryAcquireAsync(
            tenantId, key, requestHash, timeProvider.GetUtcNow(), context.RequestAborted);

        switch (acquisition.Outcome)
        {
            case IdempotencyOutcome.Acquired:
                await ExecuteAndStoreAsync(context, store, tenantId, key, timeProvider);
                break;

            case IdempotencyOutcome.Completed:
                await ReplayAsync(context, acquisition.Record!);
                break;

            case IdempotencyOutcome.InProgress:
                await WriteProblemAsync(context, StatusCodes.Status409Conflict, "idempotency_request_in_progress",
                    "Uma requisição com esta Idempotency-Key ainda está em processamento. Tente novamente em instantes.");
                break;

            case IdempotencyOutcome.HashMismatch:
                await WriteProblemAsync(context, StatusCodes.Status422UnprocessableEntity, "idempotency_key_reused",
                    "Esta Idempotency-Key já foi usada com um conteúdo diferente.");
                break;

            default:
                throw new InvalidOperationException($"Resultado de idempotência desconhecido: {acquisition.Outcome}.");
        }
    }

    private async Task ExecuteAndStoreAsync(
        HttpContext context, IIdempotencyStore store, TenantId tenantId, string key, TimeProvider timeProvider)
    {
        // Captura a resposta em memória para poder guardá-la.
        var originalBody = context.Response.Body;
        await using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await next(context);
        }
        catch
        {
            // Exceção = nada foi concluído: libera a chave para nova tentativa.
            await store.ReleaseAsync(tenantId, key, CancellationToken.None);
            throw;
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        var statusCode = context.Response.StatusCode;

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            // Falha do servidor: não guardamos; o cliente deve poder tentar de novo.
            await store.ReleaseAsync(tenantId, key, CancellationToken.None);
        }
        else
        {
            // CancellationToken.None: mesmo que o cliente desista agora, o registro precisa ser concluído.
            await store.CompleteAsync(
                tenantId,
                key,
                statusCode,
                context.Response.ContentType,
                context.Response.Headers.Location.ToString() is { Length: > 0 } location ? location : null,
                buffer.ToArray(),
                timeProvider.GetUtcNow(),
                CancellationToken.None);
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(originalBody, context.RequestAborted);
    }

    private static async Task ReplayAsync(HttpContext context, IdempotencyRecord record)
    {
        context.Response.StatusCode = record.ResponseStatusCode ?? StatusCodes.Status200OK;

        if (record.ResponseContentType is not null)
            context.Response.ContentType = record.ResponseContentType;

        if (record.ResponseLocation is not null)
            context.Response.Headers.Location = record.ResponseLocation;

        context.Response.Headers[ReplayedHeaderName] = "true";

        if (record.ResponseBody is { Length: > 0 } body)
            await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>SHA-256 de "método + caminho + corpo": detecta reuso da chave com outro conteúdo.</summary>
    private static async Task<string> ComputeRequestHashAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        // Permite ler o corpo aqui e de novo no model binding do controller.
        request.EnableBuffering();

        using var content = new MemoryStream();
        await request.Body.CopyToAsync(content, cancellationToken);
        request.Body.Position = 0;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{request.Method} {request.Path}\n"));
        hash.AppendData(content.ToArray());

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static Task WriteProblemAsync(HttpContext context, int statusCode, string code, string detail) =>
        Results.Problem(
                statusCode: statusCode,
                detail: detail,
                extensions: new Dictionary<string, object?> { ["code"] = code })
            .ExecuteAsync(context);
}