using Payments.Api.Modules.Payments.Domain;

namespace Payments.Api.Modules.Payments.Infrastructure;

/// <summary>Puerto hacia la pasarela de pago (borde externo intercambiable).</summary>
public interface IPaymentProvider
{
    Task<ProviderResult> ChargeAsync(Payment payment, CancellationToken ct);
}

public sealed record ProviderResult(bool Approved, bool Failed, string? Reference, string? Reason);

/// <summary>
/// Proveedor simulado con resultados controlables por los centavos del monto:
/// *.13 → rechazado, *.99 → fallo/timeout, resto → aprobado.
/// Permite probar reintentos y estados sin una pasarela real ni datos de tarjeta.
/// </summary>
public sealed class SimulatedPaymentProvider : IPaymentProvider
{
    public async Task<ProviderResult> ChargeAsync(Payment payment, CancellationToken ct)
    {
        await Task.Delay(50, ct);
        var cents = (int)((payment.Amount - Math.Truncate(payment.Amount)) * 100);
        return cents switch
        {
            13 => new ProviderResult(false, false, null, "Rechazado por el proveedor (simulado)"),
            99 => new ProviderResult(false, true, null, "Timeout del proveedor (simulado)"),
            _ => new ProviderResult(true, false, $"sim_{Guid.NewGuid():N}"[..20], null)
        };
    }
}
