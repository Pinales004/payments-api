namespace Payments.Api.Modules.Payments.Contracts;

/// <summary>Eventos de integración que publica el módulo Payments (vía outbox → RabbitMQ).</summary>
public sealed record PaymentRequested(Guid PaymentId, string MerchantId, DateTimeOffset OccurredAt);
public sealed record PaymentFinalized(Guid PaymentId, string MerchantId, string Status, decimal Amount,
    string Currency, string? WebhookUrl, DateTimeOffset OccurredAt);

public static class PaymentEventTypes
{
    public const string Requested = "payment.requested";
    public const string Finalized = "payment.finalized";
}
