namespace Payments.Api.Modules.Payments.Domain;

public enum PaymentStatus { Pending, Processing, Approved, Rejected, Failed }

public sealed record Money
{
    public decimal Amount { get; }
    public string Currency { get; }
    public Money(decimal amount, string currency)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount), "El monto debe ser mayor que cero.");
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3)
            throw new ArgumentException("La moneda debe ser un código ISO de 3 letras.", nameof(currency));
        Amount = decimal.Round(amount, 2);
        Currency = currency.Trim().ToUpperInvariant();
    }
}

public sealed record IdempotencyKey
{
    public string Value { get; }
    public IdempotencyKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
            throw new ArgumentException("Idempotency-Key es requerida (máx. 128 caracteres).", nameof(value));
        Value = value.Trim();
    }
}

public sealed class PaymentStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PaymentId { get; set; }
    public PaymentStatus? FromStatus { get; set; }
    public PaymentStatus ToStatus { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Agregado Payment: concentra las invariantes y la máquina de estados.</summary>
public sealed class Payment
{
    private Payment() { } // EF Core
    private Payment(Guid id, string merchantId, Money money, IdempotencyKey key, string payloadHash, string? webhookUrl)
    {
        Id = id; MerchantId = merchantId; Amount = money.Amount; Currency = money.Currency;
        IdempotencyKey = key.Value; PayloadHash = payloadHash; WebhookUrl = webhookUrl;
        Status = PaymentStatus.Pending; CreatedAt = UpdatedAt = DateTimeOffset.UtcNow;
        History.Add(new PaymentStatusHistory { PaymentId = id, FromStatus = null, ToStatus = PaymentStatus.Pending, Reason = "Pago creado" });
    }

    public Guid Id { get; private set; }
    public string MerchantId { get; private set; } = "";
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public PaymentStatus Status { get; private set; }
    public string IdempotencyKey { get; private set; } = "";
    public string PayloadHash { get; private set; } = "";
    public string? WebhookUrl { get; private set; }
    public string? ProviderReference { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public byte[] RowVersion { get; private set; } = new byte[8];
    public List<PaymentStatusHistory> History { get; private set; } = [];

    public bool IsFinal => Status is PaymentStatus.Approved or PaymentStatus.Rejected or PaymentStatus.Failed;

    public static Payment Create(string merchantId, Money money, IdempotencyKey key, string payloadHash, string? webhookUrl)
        => new(Guid.NewGuid(), merchantId, money, key, payloadHash, webhookUrl);

    public void StartProcessing() => Transition(PaymentStatus.Processing, "Procesamiento iniciado");
    public void Approve(string providerReference) { ProviderReference = providerReference; Transition(PaymentStatus.Approved, "Aprobado por el proveedor"); }
    public void Reject(string reason) => Transition(PaymentStatus.Rejected, reason);
    public void Fail(string reason) => Transition(PaymentStatus.Failed, reason);

    private void Transition(PaymentStatus next, string reason)
    {
        var allowed = (Status, next) switch
        {
            (PaymentStatus.Pending, PaymentStatus.Processing) => true,
            (PaymentStatus.Processing, PaymentStatus.Approved) => true,
            (PaymentStatus.Processing, PaymentStatus.Rejected) => true,
            (PaymentStatus.Processing, PaymentStatus.Failed) => true,
            _ => false
        };
        if (!allowed) throw new InvalidOperationException($"Transición inválida: {Status} -> {next}.");
        History.Add(new PaymentStatusHistory { PaymentId = Id, FromStatus = Status, ToStatus = next, Reason = reason });
        Status = next; UpdatedAt = DateTimeOffset.UtcNow;
    }
}
