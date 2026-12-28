using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Payments.Api.Modules.Payments.Contracts;
using Payments.Api.Modules.Payments.Domain;
using Payments.Api.Modules.Payments.Infrastructure;
using Payments.Api.Shared.Messaging;
using Payments.Api.Shared.Outbox;

namespace Payments.Api.Modules.Payments.Features.ProcessPayment;

/// <summary>Procesa el pago contra el proveedor; idempotente vía inbox + estado final.</summary>
public sealed class ProcessPaymentHandler(PaymentsDbContext db, IPaymentProvider provider)
{
    public async Task HandleAsync(Guid messageId, PaymentRequested evt, CancellationToken ct)
    {
        if (await db.InboxMessages.AnyAsync(m => m.MessageId == messageId && m.Consumer == nameof(ProcessPaymentHandler), ct))
            return; // ya procesado
        var payment = await db.Payments.Include(p => p.History)
            .FirstOrDefaultAsync(p => p.Id == evt.PaymentId, ct)
            ?? throw new InvalidOperationException($"Pago {evt.PaymentId} no encontrado.");
        if (!payment.IsFinal)
        {
            if (payment.Status == PaymentStatus.Pending) payment.StartProcessing();
            var result = await provider.ChargeAsync(payment, ct);
            if (result.Approved) payment.Approve(result.Reference!);
            else if (result.Failed) payment.Fail(result.Reason!);
            else payment.Reject(result.Reason!);
            db.OutboxMessages.Add(OutboxMessage.From(PaymentEventTypes.Finalized,
                new PaymentFinalized(payment.Id, payment.MerchantId, payment.Status.ToString(),
                    payment.Amount, payment.Currency, payment.WebhookUrl, DateTimeOffset.UtcNow)));
        }
        db.InboxMessages.Add(new InboxMessage { MessageId = messageId, Consumer = nameof(ProcessPaymentHandler) });
        await db.SaveChangesAsync(ct);
    }
}

public sealed class ProcessPaymentConsumer(
    RabbitMqConnection connection, RabbitMqOptions options, IServiceScopeFactory scopes,
    ILogger<ProcessPaymentConsumer> logger) : RabbitMqConsumer(connection, options, logger)
{
    protected override string QueueName => "payments.process";
    protected override string RoutingKey => PaymentEventTypes.Requested;
    protected override async Task HandleAsync(Guid messageId, string payloadJson, CancellationToken ct)
    {
        var evt = JsonSerializer.Deserialize<PaymentRequested>(payloadJson)
            ?? throw new InvalidOperationException("Evento payment.requested inválido.");
        using var scope = scopes.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProcessPaymentHandler>();
        await handler.HandleAsync(messageId, evt, ct);
    }
}
