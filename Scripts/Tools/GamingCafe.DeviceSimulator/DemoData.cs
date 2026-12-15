using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GamingCafe.DeviceSimulator;

/// <summary>
/// "demo-data" scenario: creates sample data for device enrollment, authentication, heartbeat,
/// online/offline monitoring and remote commands by driving the real API exactly as agents and
/// staff would, and checks every step. Each check prints PASS or FAIL; the exit code is the
/// number of failures. Every record it creates is labelled with the device prefix (default GCMS-DEMO).
/// </summary>
public static class DemoData
{
    private static int _failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}: {what}");
        if (!ok) _failures++;
    }

    private static async Task<JsonElement?> FindDeviceAsync(HttpClient admin, Guid id, CancellationToken ct)
    {
        var list = await admin.GetFromJsonAsync<JsonElement>("/api/devices", ct);
        foreach (var d in list.EnumerateArray())
            if (d.TryGetProperty("id", out var p) && p.GetGuid() == id) return d;
        return null;
    }

    private static string Prop(JsonElement? e, string name) =>
        e is { } v && v.TryGetProperty(name, out var p) ? p.ToString() : "";

    private static async Task<JsonElement?> DispatchAsync(HttpClient admin, Guid deviceId, string type, string reason, CancellationToken ct)
    {
        var resp = await admin.PostAsJsonAsync("/api/devices/commands/dispatch", new { DeviceId = deviceId, CommandType = type, Reason = reason, ExpirySeconds = 300 }, ct);
        Check(resp.IsSuccessStatusCode, $"dispatch {type} -> HTTP {(int)resp.StatusCode}");
        return resp.IsSuccessStatusCode ? await resp.Content.ReadFromJsonAsync<JsonElement>(ct) : null;
    }

    private static async Task<string> CommandStatusAsync(HttpClient admin, Guid deviceId, string type, CancellationToken ct)
    {
        var list = await admin.GetFromJsonAsync<JsonElement>($"/api/devices/commands/{deviceId}", ct);
        foreach (var c in list.EnumerateArray())
            if (Prop(c, "commandType") == type) return Prop(c, "commandStatus");
        return "(none)";
    }

    public static async Task<int> RunAsync(SimulatorOptions opts, HttpClient admin, CancellationToken ct)
    {
        using var anonymous = new HttpClient { BaseAddress = admin.BaseAddress };
        var devices = Enumerable.Range(1, 7).Select(i => new SimulatedDevice(i, opts.DevicePrefix, opts.ServerUrl)).ToList();
        SimulatedDevice Pc(int n) => devices[n - 1];

        try
        {
            Console.WriteLine("\n[1] Enrollment (DEV-MAN-07)");
            foreach (var d in devices) await d.RegisterAsync(anonymous, ct);
            Check(true, $"{devices.Count} devices registered as PENDING");

            var again = await Pc(1).TryRegisterAgainAsync(anonymous, ct);
            Check(again == HttpStatusCode.OK, $"duplicate registration with the same certificate is idempotent -> HTTP {(int)again}");
            await using (var impostor = new SimulatedDevice(1, opts.DevicePrefix, opts.ServerUrl))
            {
                var clash = await impostor.TryRegisterAgainAsync(anonymous, ct);
                Check(clash == HttpStatusCode.Conflict, $"same device code with a different certificate is refused -> HTTP {(int)clash} (expected 409)");
            }
            var noAuthQueue = await anonymous.GetAsync("/api/devices/approvals/pending", ct);
            Check(noAuthQueue.StatusCode == HttpStatusCode.Unauthorized, $"approval queue without a staff token -> HTTP {(int)noAuthQueue.StatusCode} (expected 401)");
            var challengePending = await Pc(5).TryChallengeAsync(anonymous, ct);
            Check(challengePending == HttpStatusCode.Unauthorized, $"pending device cannot get a login challenge -> HTTP {(int)challengePending} (expected 401)");

            var pending = await admin.GetFromJsonAsync<JsonElement>("/api/devices/approvals/pending", ct);
            Check(pending.EnumerateArray().Count(p => Prop(p, "deviceCode").StartsWith(opts.DevicePrefix)) >= devices.Count,
                "all demo devices are visible in the staff approval queue");

            foreach (var n in new[] { 1, 2, 3, 4, 7 }) await Pc(n).ApproveAsync(admin, ct);
            var reject = await admin.PostAsync($"/api/devices/approvals/{Pc(6).BackendDeviceId}/reject", null, ct);
            Check(reject.IsSuccessStatusCode, $"{Pc(6).DeviceCode} rejected by staff -> HTTP {(int)reject.StatusCode}");
            var rejectedChallenge = await Pc(6).TryChallengeAsync(anonymous, ct);
            Check(rejectedChallenge == HttpStatusCode.Unauthorized, $"rejected device cannot log in -> HTTP {(int)rejectedChallenge} (expected 401)");
            Console.WriteLine($"  INFO: {Pc(5).DeviceCode} is left PENDING on purpose (shows in Pending approvals).");

            Console.WriteLine("\n[2] Device authentication and SignalR (DEV-MAN-05)");
            var badSignature = await Pc(2).TryLoginWithInvalidSignatureAsync(anonymous, ct);
            Check(badSignature == HttpStatusCode.Unauthorized, $"forged challenge signature -> HTTP {(int)badSignature} (expected 401, logged as security event)");
            foreach (var n in new[] { 1, 2, 3, 4, 7 })
            {
                await Pc(n).AuthenticateAsync(anonymous, ct);
                await Pc(n).ConnectSignalRAsync(ct);
            }
            Check(true, "5 approved devices authenticated (RSA challenge -> device JWT) and connected to /hubs/agent");

            Console.WriteLine("\n[3] Heartbeat and online status (DEV-MAN-05/07)");
            foreach (var n in new[] { 1, 2, 3, 4, 7 }) await Pc(n).SendHeartbeatOnceAsync(ct);
            await Task.Delay(2000, ct);
            foreach (var n in new[] { 1, 2, 3 })
                Check(Prop(await FindDeviceAsync(admin, Pc(n).BackendDeviceId, ct), "isOnline") == "True", $"{Pc(n).DeviceCode} shows Online after heartbeat");

            Console.WriteLine("\n[4] Maintenance and revocation");
            var maint = await admin.PatchAsJsonAsync($"/api/devices/{Pc(3).BackendDeviceId}/maintenance", new { IsMaintenance = true, Reason = "Demo: graphics driver update" }, ct);
            Check(maint.IsSuccessStatusCode, $"{Pc(3).DeviceCode} put into maintenance -> HTTP {(int)maint.StatusCode}");
            var revoke = await admin.PostAsync($"/api/devices/approvals/{Pc(7).BackendDeviceId}/revoke", null, ct);
            Check(revoke.IsSuccessStatusCode, $"{Pc(7).DeviceCode} revoked -> HTTP {(int)revoke.StatusCode}");
            var revokedChallenge = await Pc(7).TryChallengeAsync(anonymous, ct);
            Check(revokedChallenge == HttpStatusCode.Unauthorized, $"revoked device cannot log in again -> HTTP {(int)revokedChallenge} (expected 401)");

            Console.WriteLine("\n[5] Remote commands and acknowledgement (DEV-MAN-05)");
            await DispatchAsync(admin, Pc(1).BackendDeviceId, "GET_STATUS", "Demo: refresh telemetry", ct);
            await DispatchAsync(admin, Pc(2).BackendDeviceId, "LOCK", "Demo: lock workstation", ct);
            await DispatchAsync(admin, Pc(1).BackendDeviceId, "RESTART", "Demo: restart after update", ct);
            await Task.Delay(3000, ct);
            Check(await CommandStatusAsync(admin, Pc(1).BackendDeviceId, "GET_STATUS", ct) == "SUCCEEDED", "GET_STATUS acknowledged by the agent -> SUCCEEDED");
            Check(await CommandStatusAsync(admin, Pc(2).BackendDeviceId, "LOCK", ct) == "SUCCEEDED", "LOCK acknowledged by the agent -> SUCCEEDED");
            var badCommand = await admin.PostAsJsonAsync("/api/devices/commands/dispatch", new { DeviceId = Pc(1).BackendDeviceId, CommandType = "FORMAT_C_DRIVE", Reason = "Demo: must be refused" }, ct);
            Check(badCommand.StatusCode == HttpStatusCode.BadRequest, $"command outside the allow-list refused -> HTTP {(int)badCommand.StatusCode} (expected 400)");
            var pendingCommand = await admin.PostAsJsonAsync("/api/devices/commands/dispatch", new { DeviceId = Pc(5).BackendDeviceId, CommandType = "LOCK", Reason = "Demo: must be refused" }, ct);
            Check(pendingCommand.StatusCode == HttpStatusCode.BadRequest, $"command to an unapproved device refused -> HTTP {(int)pendingCommand.StatusCode} (expected 400)");

            Console.WriteLine("\n[6] Offline detection and Wake-on-LAN (DEV-MAN-05/08)");
            await Pc(4).DisposeAsync(); // PC 04 "loses power": no more heartbeats
            Console.WriteLine($"  INFO: {Pc(4).DeviceCode} stopped sending heartbeats; waiting for the server timeout...");
            bool offline = false;
            for (int i = 0; i < 20 && !offline; i++)
            {
                await Task.Delay(3000, ct);
                foreach (var n in new[] { 1, 2, 3 }) await Pc(n).SendHeartbeatOnceAsync(ct);
                offline = Prop(await FindDeviceAsync(admin, Pc(4).BackendDeviceId, ct), "isOnline") == "False";
            }
            Check(offline, $"{Pc(4).DeviceCode} marked Offline by DeviceTimeoutBackgroundService");
            await DispatchAsync(admin, Pc(4).BackendDeviceId, "WAKE", "Demo: wake the sleeping PC", ct);
            var wake = await CommandStatusAsync(admin, Pc(4).BackendDeviceId, "WAKE", ct);
            Check(wake == "SUCCEEDED", $"WAKE handled by the server (magic packet sent to the recorded MAC) -> {wake}");

            Console.WriteLine($"\n[RESULT] {(_failures == 0 ? "ALL CHECKS PASSED" : $"{_failures} CHECK(S) FAILED")}");
            Console.WriteLine($"[KEEP-ALIVE] {Pc(1).DeviceCode}..{Pc(3).DeviceCode} keep sending heartbeats so the dashboard shows them Online. Press Ctrl+C to stop.");
            var loops = new[] { 1, 2, 3 }.Select(n => Pc(n).RunHeartbeatLoopAsync(opts.HeartbeatIntervalSeconds, ct));
            try { await Task.WhenAll(loops); } catch (OperationCanceledException) { }
        }
        catch (OperationCanceledException) { Console.WriteLine("[SIMULATOR] Stopped."); }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL: unexpected error: {ex.GetType().Name}: {ex.Message}");
            _failures++;
        }
        finally
        {
            foreach (var d in devices)
            {
                try { await d.DisposeAsync(); } catch (ObjectDisposedException) { }
            }
        }
        return _failures;
    }
}
