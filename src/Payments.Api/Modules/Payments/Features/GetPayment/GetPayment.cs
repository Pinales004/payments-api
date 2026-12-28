using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Infrastructure;

namespace Payments.Api.Modules.Payments.Features.GetPayment;

public sealed record PaymentHistoryItem(string? From, string To, string? Reason, DateTimeOffset At);
public sealed record GetPaymentResponse(Guid Id, string MerchantId, string Status, decimal Amount, string Currency,
    string? ProviderReference, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, List<PaymentHistoryItem> History);

public sealed class GetPaymentHandler(PaymentsDbContext db)
{
    public async Task<GetPaymentResponse?> HandleAsync(Guid id, CancellationToken ct)
    {
        var p = await db.Payments.AsNoTracking().Include(x => x.History)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null ? null : new GetPaymentResponse(p.Id, p.MerchantId, p.Status.ToString(), p.Amount,
            p.Currency, p.ProviderReference, p.CreatedAt, p.UpdatedAt,
            p.History.OrderBy(h => h.CreatedAt)
                .Select(h => new PaymentHistoryItem(h.FromStatus?.ToString(), h.ToStatus.ToString(), h.Reason, h.CreatedAt))
                .ToList());
    }
}

public static class GetPaymentEndpoint
{
    public static void Map(WebApplication app) => app.MapGet("/payments/{id:guid}", async (
        Guid id, GetPaymentHandler handler, CancellationToken ct) =>
        await handler.HandleAsync(id, ct) is { } response ? Results.Ok(response) : Results.NotFound()
    ).WithTags("Payments");
}
