using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.IntegrationTests;

public class PostgreSqlIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public PostgreSqlIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthEndpoint_ConnectsToRealPostgreSql_AndReturnsHealthy()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/health");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var health = await response.Content.ReadFromJsonAsync<ServerHealthResponseDto>();
        health.Should().NotBeNull();
        health!.DatabaseConnected.Should().BeTrue();
        health.Status.Should().Be("Healthy");
    }

    [Fact]
    public async Task PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();

        // Verify we are running against real Npgsql PostgreSQL (not InMemory)
        db.Database.IsNpgsql().Should().BeTrue();

        await using var tx = await db.Database.BeginTransactionAsync();

        var deviceRepo = new DeviceRepository(db);
        var sessionRepo = new SessionRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);
        var pricing = new PricingEngine(sessionRepo);
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricing, logRepo, cmdService);

        // 1. Register Device with inet, macaddr, and cidr values
        var deviceCode = $"PG-{Guid.NewGuid().ToString()[..8].ToUpper()}";
        var deviceService = new DeviceService(deviceRepo, logRepo);
        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = deviceCode,
            DisplayName = "PostgreSQL Integration Rig",
            Hostname = "PG-RIG-01",
            CertificateThumbprint = $"TH-{Guid.NewGuid():N}",
            NetworkInterfaces = new List<NetworkInterfaceDto>
            {
                new()
                {
                    InterfaceName = "Ethernet",
                    MacAddress = "AA:BB:CC:DD:EE:FF",
                    IpAddress = "192.168.1.50",
                    SubnetCidr = "192.168.1.0/24",
                    IsPrimary = true,
                    WolEnabled = true,
                    WolSupported = true
                }
            }
        });

        reg.RegistrationStatus.Should().Be("PENDING");

        // 2. Approve device (using seeded admin ID)
        var adminId = Guid.Parse("00000000-0000-0000-0000-000000000100");
        bool approved = await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);
        approved.Should().BeTrue();

        // 3. Record Heartbeat with inet SourceIp & DeviceStatus LastIpAddress
        await deviceRepo.AddHeartbeatAsync(new DeviceHeartbeat
        {
            DeviceId = reg.BackendDeviceId,
            AgentVersion = "1.0.0",
            SourceIp = "192.168.1.50",
            ReceivedAt = DateTime.UtcNow
        });
        await deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = reg.BackendDeviceId,
            LastSeenAt = DateTime.UtcNow,
            LastIpAddress = "192.168.1.50",
            ReportedPowerState = "ON",
            LastStatusChangeAt = DateTime.UtcNow
        });

        // 4. Create Customer & Start Session (verifies UNLOCK constraint, Invoice, Payment, and SessionEvents)
        var customer = await sessionRepo.CreateCustomerAsync(new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = $"CUST-{Guid.NewGuid().ToString()[..6]}",
            Name = "PG Integration Gamer",
            Phone = "9876543210",
            IsActive = true
        });

        var sessionDto = await sessionService.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            DurationMinutes = 60,
            PricingType = "HOURLY",
            PaymentMethod = "UPI"
        }, adminId);

        sessionDto.SessionStatus.Should().Be("ACTIVE");
        sessionDto.CustomerId.Should().Be(customer.Id);

        // 5. Pause, Resume, Extend, Cancel (Refund)
        await sessionService.PauseSessionAsync(sessionDto.Id, adminId);
        await sessionService.ResumeSessionAsync(sessionDto.Id, adminId);
        await sessionService.ExtendSessionAsync(sessionDto.Id, new ExtendSessionRequestDto
        {
            AdditionalMinutes = 30,
            PaymentMethod = "CASH"
        }, adminId);
        await sessionService.CancelSessionAsync(sessionDto.Id, adminId, "PG Integration Refund Test");

        // 6. Verify compatibility VIEW session_transactions reads from session_payments!
        var txRows = await sessionRepo.GetTransactionsForSessionAsync(sessionDto.Id);
        txRows.Should().HaveCount(3); // INITIAL_PAYMENT, EXTENSION_PAYMENT, REFUND
        txRows[0].TransactionType.Should().Be("INITIAL_PAYMENT");
        txRows[1].TransactionType.Should().Be("EXTENSION_PAYMENT");
        txRows[2].TransactionType.Should().Be("REFUND");
        txRows[2].Amount.Should().BeNegative();

        // Rollback transaction so test leaves zero test records in gamingcafe_gcms
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task DeviceJwt_IsBlockedFromAdminSessionsController_With403Forbidden()
    {
        var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var jwtService = scope.ServiceProvider.GetRequiredService<GamingCafe.Api.Authentication.IJwtTokenService>();

        var deviceToken = jwtService.GenerateDeviceToken(new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-ROGUE"
        }, "THUMB-ROGUE");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
        var resp = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = Guid.NewGuid(),
            CustomerName = "Attacker",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
