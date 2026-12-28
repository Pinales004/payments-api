using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Payments.Api.Modules.Payments.Contracts;
using Payments.Api.Modules.Payments.Domain;
using Payments.Api.Modules.Payments.Infrastructure;
using Payments.Api.Shared.Outbox;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Payments.Api.Modules.Payments.Features.CreatePayment;

public sealed record CreatePaymentRequest(decimal Amount, string Currency, string? WebhookUrl);
public sealed record CreatePaymentResponse(Guid Id, string Status, decimal Amount, string Currency, DateTimeOffset CreatedAt);

public static class CreatePaymentValidator
{
    public static string? Validate(CreatePaymentRequest req, string? idempotencyKey)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return "Falta el header Idempotency-Key.";
        if (req.Amount <= 0) return "Amount debe ser mayor que cero.";
        if (string.IsNullOrWhiteSpace(req.Currency) || req.Currency.Trim().Length != 3)
            return "Currency debe ser un código ISO de 3 letras.";
        if (req.WebhookUrl is not null &&
            (!Uri.TryCreate(req.WebhookUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && uri.Host != "localhost"))
            return "WebhookUrl debe ser una URL HTTPS válida.";
        return null;
    }
}

public sealed class CreatePaymentHandler(PaymentsDbContext db)
{
    public async Task<(CreatePaymentResponse Response, bool Created, bool Conflict)> HandleAsync(
        string merchantId, string idempotencyKey, CreatePaymentRequest req, CancellationToken ct)
    {
        var hash = PayloadHash(merchantId, req);
        var existing = await db.Payments.AsNoTracking()
            .FirstOrDefaultAsync(p => p.MerchantId == merchantId && p.IdempotencyKey == idempotencyKey, ct);
        if (existing is not null)
            return (ToResponse(existing), false, existing.PayloadHash != hash);

        var payment = Payment.Create(merchantId, new Money(req.Amount, req.Currency),
            new IdempotencyKey(idempotencyKey), hash, req.WebhookUrl);
        db.Payments.Add(payment);
        // Outbox transaccional: pago + evento se guardan en la misma transacción.
        db.OutboxMessages.Add(OutboxMessage.From(PaymentEventTypes.Requested,
            new PaymentRequested(payment.Id, merchantId, DateTimeOffset.UtcNow)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Carrera: otra petición con la misma clave ganó; se devuelve la existente.
            // Si no hay ganadora, era otro error de base de datos: se relanza.
            db.ChangeTracker.Clear();
            var winner = await db.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.MerchantId == merchantId && p.IdempotencyKey == idempotencyKey, ct);
            if (winner is null) throw;
            return (ToResponse(winner), false, winner.PayloadHash != hash);
        }
        return (ToResponse(payment), true, false);
    }

    public static string PayloadHash(string merchantId, CreatePaymentRequest req)
    {
        var json = JsonSerializer.Serialize(new { merchantId, req.Amount, Currency = req.Currency.ToUpperInvariant(), req.WebhookUrl });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static CreatePaymentResponse ToResponse(Payment p)
        => new(p.Id, p.Status.ToString(), p.Amount, p.Currency, p.CreatedAt);
}

public static class CreatePaymentEndpoint
{
    internal const string Name = "CreatePayment";
    internal const string IdempotencyHeader = "Idempotency-Key";
    internal const string MerchantHeader = "X-Merchant-Id";

    public static void Map(WebApplication app) => app.MapPost("/payments", async (
        HttpRequest http, CreatePaymentRequest req, CreatePaymentHandler handler, CancellationToken ct) =>
    {
        var key = http.Headers[IdempotencyHeader].FirstOrDefault();
        if (CreatePaymentValidator.Validate(req, key) is { } error)
            return Results.Problem(error, statusCode: StatusCodes.Status400BadRequest);
        var merchantId = http.Headers[MerchantHeader].FirstOrDefault() ?? "demo-merchant";
        var (response, created, conflict) = await handler.HandleAsync(merchantId, key!, req, ct);
        if (conflict)
            return Results.Problem("La Idempotency-Key ya se usó con otro payload.", statusCode: StatusCodes.Status409Conflict);
        return created
            ? Results.Created($"/payments/{response.Id}", response)
            : Results.Ok(response);
    }).WithName(Name).WithTags("Payments");
}

internal sealed class CreatePaymentSwaggerFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var endpointName = context.ApiDescription.ActionDescriptor.EndpointMetadata
            .OfType<IEndpointNameMetadata>().FirstOrDefault()?.EndpointName;
        if (endpointName != CreatePaymentEndpoint.Name)
            return;

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = CreatePaymentEndpoint.IdempotencyHeader,
            In = ParameterLocation.Header,
            Required = true,
            Description = "Clave única para reintentar el mismo pago sin duplicarlo.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = CreatePaymentEndpoint.MerchantHeader,
            In = ParameterLocation.Header,
            Description = "Identificador del comercio. Si se omite, se usa demo-merchant.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }
}
