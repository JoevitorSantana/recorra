using System.Globalization;
using System.Text.RegularExpressions;
using Recorra.PspSimulator;
using Recorra.PspSimulator.Bank;
using Recorra.PspSimulator.Ledger;
using Recorra.PspSimulator.Webhooks;

var builder = WebApplication.CreateBuilder(args);

// Lido depois do Build (e não aqui): os testes conseguem sobrescrever a configuração.
builder.Services.AddSingleton(provider =>
    provider.GetRequiredService<IConfiguration>().GetSection(SimulatorOptions.SectionName).Get<SimulatorOptions>()
    ?? new SimulatorOptions());

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PspLedger>();
builder.Services.AddSingleton<SimulatedPayer>();
builder.Services.AddSingleton<PspBank>();
builder.Services.AddSingleton<WebhookDispatcher>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<WebhookDispatcher>());
builder.Services.AddHttpClient("webhooks", client => client.Timeout = TimeSpan.FromSeconds(5));

var app = builder.Build();

// ================= API do "banco": autenticação + caos =================
var bank = app.MapGroup("")
    .AddEndpointFilter(async (context, next) =>
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<SimulatorOptions>();

        if (context.HttpContext.Request.Headers.Authorization.ToString() != $"Bearer {options.ClientSecret}")
            return Results.Problem(statusCode: 401, title: "Credencial inválida");

        var chaos = options.Chaos;
        if (chaos.LatencyMaxMs > 0)
            await Task.Delay(Random.Shared.Next(chaos.LatencyMinMs, chaos.LatencyMaxMs + 1));

        if (Random.Shared.NextDouble() < chaos.ErrorRate)
            return Results.Problem(statusCode: 503, title: "PSP indisponível (caos, antes de processar)");

        var result = await next(context);

        // O pior caso: o banco fez, mas o cliente recebe erro e não sabe que deu certo.
        if (Random.Shared.NextDouble() < chaos.ErrorAfterProcessingRate)
            return Results.Problem(statusCode: 500, title: "Erro interno (caos, depois de processar)");

        return result;
    });

bank.MapPut("/cob/{txid}", (string txid, CobRequest request, PspBank psp) =>
{
    if (!Validation.IsTxid(txid) || !Validation.TryParseMoney(request.Valor, out var amount) || request.ExpiracaoSegundos <= 0)
        return Results.BadRequest(new ErrorBody("requisicao_invalida"));

    var (outcome, charge) = psp.CreateImmediate(txid, amount, request.ExpiracaoSegundos);
    return outcome switch
    {
        CreateOutcome.Conflict => Results.Conflict(new ErrorBody("txid_ja_utilizado_com_outro_conteudo")),
        CreateOutcome.Created => Results.Created($"/cob/{txid}", CobResponse.From(charge!)),
        _ => Results.Ok(CobResponse.From(charge!)),
    };
});

bank.MapPatch("/cob/{txid}", (string txid, PspBank psp) => CancelResult(psp.Cancel(txid)));
bank.MapPatch("/cobr/{txid}", (string txid, PspBank psp) => CancelResult(psp.Cancel(txid)));

bank.MapPut("/rec/{idRec}", (string idRec, RecRequest request, PspBank psp) =>
{
    if (!Validation.IsTxid(idRec) || !Validation.TryParseMoney(request.ValorMaximo, out var maxAmount)
        || string.IsNullOrWhiteSpace(request.Devedor?.Documento) || string.IsNullOrWhiteSpace(request.Devedor.Nome))
        return Results.BadRequest(new ErrorBody("requisicao_invalida"));

    var (outcome, recurrence) = psp.CreateRecurrence(idRec, request.Devedor.Nome, request.Devedor.Documento, maxAmount);
    return outcome switch
    {
        CreateOutcome.Conflict => Results.Conflict(new ErrorBody("idrec_ja_utilizado_com_outro_conteudo")),
        CreateOutcome.Created => Results.Created($"/rec/{idRec}", new RecResponse(recurrence!.Id, recurrence.Status)),
        _ => Results.Ok(new RecResponse(recurrence!.Id, recurrence.Status)),
    };
});

bank.MapPut("/cobr/{txid}", (string txid, CobrRequest request, PspBank psp) =>
{
    if (!Validation.IsTxid(txid) || !Validation.TryParseMoney(request.Valor, out var amount))
        return Results.BadRequest(new ErrorBody("requisicao_invalida"));

    var (outcome, charge) = psp.CreateRecurring(txid, request.IdRec, amount);
    return outcome switch
    {
        CreateOutcome.Invalid => Results.UnprocessableEntity(new ErrorBody("recorrencia_nao_aprovada_ou_valor_acima_do_maximo")),
        CreateOutcome.Conflict => Results.Conflict(new ErrorBody("txid_ja_utilizado_com_outro_conteudo")),
        CreateOutcome.Created => Results.Created($"/cobr/{txid}", CobResponse.From(charge!)),
        _ => Results.Ok(CobResponse.From(charge!)),
    };
});

bank.MapPut("/pix/{e2eid}/devolucao/{id}", (string e2eid, string id, DevolucaoRequest request, PspBank psp) =>
{
    if (!Validation.TryParseMoney(request.Valor, out var amount))
        return Results.BadRequest(new ErrorBody("requisicao_invalida"));

    var (outcome, refund) = psp.CreateRefund(e2eid, id, amount);
    return outcome switch
    {
        CreateOutcome.Invalid => Results.NotFound(new ErrorBody("pix_nao_encontrado_ou_valor_invalido")),
        CreateOutcome.Conflict => Results.Conflict(new ErrorBody("devolucao_ja_existe_com_outro_valor")),
        CreateOutcome.Created => Results.Created($"/pix/{e2eid}/devolucao/{id}", new DevolucaoResponse(refund!.Id, refund.Status)),
        _ => Results.Ok(new DevolucaoResponse(refund!.Id, refund.Status)),
    };
});

bank.MapGet("/pix", (DateTimeOffset inicio, DateTimeOffset fim, PspBank psp) =>
    Results.Ok(new PixListResponse(psp.ReceivedBetween(inicio, fim)
        .Select(charge => new PixItem(charge.EndToEndId!, charge.Txid, PspBank.Money(charge.Amount), charge.PaidAt!.Value))
        .ToList())));

// ================= Controles do simulador (sem autenticação, sem caos) =================
var sim = app.MapGroup("/sim");

sim.MapPost("/cob/{txid}/pay", (string txid, PspLedger ledger, PspBank psp) =>
    ledger.Charges.TryGetValue(txid, out var charge) && psp.Pay(charge) ? Results.Ok() : Results.Conflict());

sim.MapPost("/cob/{txid}/expire", (string txid, PspLedger ledger, PspBank psp) =>
    ledger.Charges.TryGetValue(txid, out var charge) && psp.Expire(charge) ? Results.Ok() : Results.Conflict());

sim.MapPost("/cobr/{txid}/fail", (string txid, PspLedger ledger, PspBank psp) =>
    ledger.Charges.TryGetValue(txid, out var charge) && psp.Fail(charge, "SALDO_INSUFICIENTE") ? Results.Ok() : Results.Conflict());

sim.MapPost("/rec/{idRec}/{action}", (string idRec, string action, PspLedger ledger, PspBank psp) =>
{
    if (!ledger.Recurrences.TryGetValue(idRec, out var recurrence))
        return Results.NotFound();

    switch (action)
    {
        case "approve": psp.SetRecurrenceStatus(recurrence, "APROVADA", "rec.aprovada"); break;
        case "reject": psp.SetRecurrenceStatus(recurrence, "REJEITADA", "rec.rejeitada"); break;
        case "cancel": psp.SetRecurrenceStatus(recurrence, "CANCELADA", "rec.cancelada"); break;
        default: return Results.BadRequest();
    }

    return Results.Ok();
});

sim.MapGet("/chaos", (SimulatorOptions options) => Results.Ok(options.Chaos));
sim.MapPut("/chaos", (ChaosOptions chaos, SimulatorOptions options) =>
{
    options.Chaos = chaos;
    return Results.Ok(options.Chaos);
});
sim.MapPut("/payer", (PayerOptions payer, SimulatorOptions options) =>
{
    options.Payer = payer;
    return Results.Ok(options.Payer);
});

sim.MapGet("/charges", (PspLedger ledger) => Results.Ok(ledger.Charges.Values.OrderByDescending(c => c.CreatedAt)));
sim.MapGet("/recurrences", (PspLedger ledger) => Results.Ok(ledger.Recurrences.Values));
sim.MapGet("/webhooks", (WebhookDispatcher webhooks) => Results.Ok(webhooks.RecentLog));

app.Run();

static IResult CancelResult(CancelOutcome outcome) => outcome switch
{
    CancelOutcome.Canceled => Results.Ok(new StatusBody("REMOVIDA_PELO_USUARIO_RECEBEDOR")),
    CancelOutcome.AlreadyPaid => Results.Conflict(new ErrorBody("cobranca_concluida")),
    _ => Results.NotFound(new ErrorBody("cobranca_nao_encontrada")),
};

// ================= Contratos do "banco" (só deste processo) =================
internal sealed record CobRequest(string Valor, int ExpiracaoSegundos, string? SolicitacaoPagador);

internal sealed record CobrRequest(string IdRec, string Valor, DateOnly DataDeVencimento);

internal sealed record CobResponse(string Txid, string Status, string Valor, string? PixCopiaECola, DateTimeOffset Criacao)
{
    public static CobResponse From(SimCharge charge) => new(
        charge.Txid,
        charge.Status,
        PspBank.Money(charge.Amount),
        charge.Kind == SimChargeKind.Immediate
            ? $"00020101021226850014br.gov.bcb.pix2563psp.simulador.local/qr/{charge.Txid}5204000053039865406{PspBank.Money(charge.Amount)}5802BR6304ABCD"
            : null,
        charge.CreatedAt);
}

internal sealed record Devedor(string Documento, string Nome);

internal sealed record RecRequest(Devedor Devedor, string ValorMaximo);

internal sealed record RecResponse(string IdRec, string Status);

internal sealed record DevolucaoRequest(string Valor, string? Descricao);

internal sealed record DevolucaoResponse(string Id, string Status);

internal sealed record PixItem(string EndToEndId, string Txid, string Valor, DateTimeOffset Horario);

internal sealed record PixListResponse(IReadOnlyList<PixItem> Pix);

internal sealed record ErrorBody(string Erro);

internal sealed record StatusBody(string Status);

internal static partial class Validation
{
    [GeneratedRegex("^[a-zA-Z0-9]{26,35}$")]
    private static partial Regex TxidPattern();

    public static bool IsTxid(string value) => TxidPattern().IsMatch(value);

    /// <summary>Valores monetários trafegam como texto ("149.90"): sem os arredondamentos de um double.</summary>
    public static bool TryParseMoney(string? value, out decimal amount) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) && amount > 0;
}