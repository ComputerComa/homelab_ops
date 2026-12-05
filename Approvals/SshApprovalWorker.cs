using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using HomelabOps.Data;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class SshApprovalWorker(IDbContextFactory<ApplicationDbContext> contexts, SshRoutes routes,
    ILogger<SshApprovalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var db = await contexts.CreateDbContextAsync(stoppingToken))
        {
            await db.ApprovalRequests.Where(item => item.State == ApprovalState.Running)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, ApprovalState.Unknown)
                    .SetProperty(item => item.Outcome, "Execution was interrupted. Verify the target before retrying.")
                    .SetProperty(item => item.FinishedUtc, DateTime.UtcNow), stoppingToken);
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await DispatchNextAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Could not process an SSH approval request.");
            }
        }
    }

    private async Task DispatchNextAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = DateTime.UtcNow;
        var request = await db.ApprovalRequests.AsNoTracking()
            .Where(item => item.State == ApprovalState.Approved && item.ExpiresUtc > now && item.RouteFingerprint != null)
            .OrderBy(item => item.RequestedUtc).FirstOrDefaultAsync(ct);
        if (request is null)
            return;

        var route = routes.Find(request.Target, request.Action);
        if (route is null || route.Fingerprint != request.RouteFingerprint)
        {
            await FinishAsync(request.Id, ApprovalState.Approved, ApprovalState.Failed,
                "The SSH configuration changed after submission. Submit a new request.");
            return;
        }

        now = DateTime.UtcNow;
        var claimed = await db.ApprovalRequests.Where(item => item.Id == request.Id &&
                item.State == ApprovalState.Approved && item.ExpiresUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, ApprovalState.Running)
                .SetProperty(item => item.StartedUtc, now), ct);
        if (claimed != 1)
            return;

        var (state, outcome) = await RunSshAsync(route, request, ct);
        await FinishAsync(request.Id, ApprovalState.Running, state, outcome);
    }

    private async Task FinishAsync(Guid id, ApprovalState expected, ApprovalState state, string outcome)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.ApprovalRequests.Where(item => item.Id == id && item.State == expected)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.State, state)
                .SetProperty(item => item.Outcome, outcome)
                .SetProperty(item => item.FinishedUtc, DateTime.UtcNow));
    }

    private async Task<(ApprovalState State, string Outcome)> RunSshAsync(SshRoute route, ApprovalRequest request,
        CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var startInfo = new ProcessStartInfo("ssh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        string[] options =
        [
            "-T", "-F", "none", "-o", "BatchMode=yes", "-o", "StrictHostKeyChecking=yes",
            "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none", "-o", "ClearAllForwardings=yes",
            "-o", "ConnectTimeout=10", "-o", $"UserKnownHostsFile={QuoteSshPath(route.KnownHostsFile)}",
            "-o", "GlobalKnownHostsFile=none", "-i", route.KeyFile,
            "-p", route.Port.ToString(CultureInfo.InvariantCulture), "-l", route.User, route.Host
        ];
        foreach (var option in options)
            startInfo.ArgumentList.Add(option);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            logger.LogWarning(error, "OpenSSH could not start for approval {RequestId}.", request.Id);
            return (ApprovalState.Failed, "OpenSSH could not be started.");
        }

        try
        {
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var payload = JsonSerializer.Serialize(new
            {
                requestId = request.Id,
                incidentId = request.IncidentId,
                action = request.Action,
                arguments = JsonSerializer.Deserialize<string[]>(request.ArgumentsJson)
            });
            try
            {
                await process.StandardInput.WriteLineAsync(payload.AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(timeout.Token));
            }
            catch
            {
                timeout.Cancel();
                await Task.WhenAll(stdout, stderr).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw;
            }

            return process.ExitCode switch
            {
                0 => (ApprovalState.Succeeded, "The guest SSH command reported success."),
                255 => (ApprovalState.Unknown, "SSH did not confirm the result. Verify the target before retrying."),
                var exit => (ApprovalState.Failed, $"The guest SSH command exited with code {exit}.")
            };
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);

            return (ApprovalState.Unknown, "SSH was interrupted. Verify the target before retrying.");
        }
    }

    private static string QuoteSshPath(string path) => "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
