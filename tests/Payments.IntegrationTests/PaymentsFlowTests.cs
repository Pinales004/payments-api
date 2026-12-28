using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Payments.Api.Modules.Payments.Contracts;
using Payments.Api.Modules.Payments.Features.ProcessPayment;
using Payments.Api.Modules.Payments.Infrastructure;

namespace Payments.IntegrationTests;

/// <summary>
/// Integración HTTP + EF Core con SQLite en memoria (sin Docker en este entorno).
/// El flujo con SQL Server + RabbitMQ reales se prueba con docker compose (ver README).
/// </summary>
public sealed class PaymentsFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Workers:Enabled", "false");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<PaymentsDbContext>>();
            _connection.Open();
            services.AddDbContext<PaymentsDbContext>(o => o.UseSqlite(_connection));
            using var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.EnsureCreated();
        });
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _connection.Dispose();
    }
}

public class PaymentsFlowTests(PaymentsFactory factory) : IClassFixture<PaymentsFactory>
{
    private HttpClient ClientWithKey(string key)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Idempotency-Key", key);
        client.DefaultRequestHeaders.Add("X-Merchant-Id", "merchant-test");
        return client;
    }

    [Fact]
    public async Task CrearPago_Idempotente_YConflictoConOtroPayload()
    {
        var client = ClientWithKey("key-flow-1");
        var body = new { amount = 250.00, currency = "USD", webhookUrl = "https://example.com/hook" };

        var first = await client.PostAsJsonAsync("/payments", body);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var created = await first.Content.ReadFromJsonAsync<PaymentDto>();
        Assert.Equal("Pending", created!.Status);

        var repeat = await client.PostAsJsonAsync("/payments", body);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        var repeated = await repeat.Content.ReadFromJsonAsync<PaymentDto>();
        Assert.Equal(created.Id, repeated!.Id);

        var conflict = await client.PostAsJsonAsync("/payments",
            new { amount = 999.00, currency = "USD", webhookUrl = "https://example.com/hook" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
    }

    [Fact]
    public async Task CrearPago_SinIdempotencyKey_400()
    {
        var client = factory.CreateClient();
        var res = await client.PostAsJsonAsync("/payments", new { amount = 10, currency = "USD" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task ProcesarPago_Aprueba_YEsIdempotente()
    {
        var client = ClientWithKey("key-flow-2");
        var res = await client.PostAsJsonAsync("/payments", new { amount = 80.00, currency = "USD" });
        var created = await res.Content.ReadFromJsonAsync<PaymentDto>();

        using var scope = factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ProcessPaymentHandler>();
        var messageId = Guid.NewGuid();
        var evt = new PaymentRequested(created!.Id, "merchant-test", DateTimeOffset.UtcNow);
        await handler.HandleAsync(messageId, evt, CancellationToken.None);
        await handler.HandleAsync(messageId, evt, CancellationToken.None); // duplicado: inbox lo ignora

        var get = await client.GetFromJsonAsync<PaymentDto>($"/payments/{created.Id}");
        Assert.Equal("Approved", get!.Status);
    }

    private sealed record PaymentDto(Guid Id, string Status, decimal Amount, string Currency);
}
