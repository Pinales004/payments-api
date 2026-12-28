using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Infrastructure;

namespace Payments.Api.Modules.Webhooks.Features.GetDeliveries;

public static class GetDeliveriesEndpoint
{
    public static void Map(WebApplication app) => app.MapGet("/payments/{id:guid}/webhook-deliveries", async (
        Guid id, PaymentsDbContext db, CancellationToken ct) =>
        Results.Ok(await db.WebhookDeliveries.AsNoTracking()
            .Where(d => d.PaymentId == id).OrderBy(d => d.CreatedAt)
            .Select(d => new
            {
                d.Id, d.Url, Status = d.Status.ToString(), d.Attempts, d.LastStatusCode,
                d.NextRetryAt, d.DeliveredAt, d.CreatedAt
            }).ToListAsync(ct))
    ).WithTags("Webhooks");
}
