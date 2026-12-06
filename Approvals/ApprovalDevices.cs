using System.Security.Cryptography;
using System.Text;
using HomelabOps.Data;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Approvals;

public sealed class ApprovalDevice
{
    public Guid Id { get; init; }
    public required string UserId { get; init; }
    public required string OperatorName { get; init; }
    public required string Label { get; init; }
    public required string SecretHash { get; set; }
    public DateTime PairingExpiresUtc { get; init; }
    public string? PushToken { get; set; }
    public DateTime? RevokedUtc { get; set; }
}

public sealed class ApprovalDelivery
{
    public Guid DeviceId { get; init; }
    public Guid RequestId { get; init; }
}

public sealed class ApprovalDevices(IDbContextFactory<ApplicationDbContext> contexts)
{
    public async Task<string> CreatePairingAsync(string userId, string name, string label)
    {
        var secret = IssueSecret();
        await using var db = await contexts.CreateDbContextAsync();
        db.ApprovalDevices.Add(new ApprovalDevice
        {
            Id = Guid.NewGuid(), UserId = userId, OperatorName = name, Label = label,
            SecretHash = Hash(secret), PairingExpiresUtc = DateTime.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync();
        return secret;
    }

    public async Task<List<ApprovalDevice>> ListAsync(string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        return await db.ApprovalDevices.AsNoTracking()
            .Where(device => device.UserId == userId && device.RevokedUtc == null &&
                (device.PushToken != null || device.PairingExpiresUtc > now)).ToListAsync();
    }

    public async Task RevokeAsync(Guid id, string userId)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.ApprovalDevices.Where(device => device.Id == id && device.UserId == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(device => device.RevokedUtc, DateTime.UtcNow)
                .SetProperty(device => device.PushToken, (string?) null));
    }

    public async Task<(Guid DeviceId, string Secret)?> PairAsync(string code, string pushToken, CancellationToken ct)
    {
        var secret = IssueSecret();
        var codeHash = Hash(code);
        var secretHash = Hash(secret);
        var now = DateTime.UtcNow;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var updated = await db.ApprovalDevices.Where(device => device.SecretHash == codeHash &&
                device.PairingExpiresUtc > now && device.RevokedUtc == null && device.PushToken == null)
            .ExecuteUpdateAsync(set => set.SetProperty(device => device.SecretHash, secretHash)
                .SetProperty(device => device.PushToken, pushToken), ct);
        if (updated != 1)
            return null;
        var id = await db.ApprovalDevices.Where(device => device.SecretHash == secretHash)
            .Select(device => device.Id).SingleAsync(ct);
        return (id, secret);
    }

    public async Task<bool> UpdateTokenAsync(string secret, string pushToken, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await Paired(db, Hash(secret)).ExecuteUpdateAsync(
            set => set.SetProperty(device => device.PushToken, pushToken), ct) == 1;
    }

    internal static IQueryable<ApprovalDevice> Paired(ApplicationDbContext db, string hash) =>
        db.ApprovalDevices.Where(device => device.SecretHash == hash && device.RevokedUtc == null && device.PushToken != null &&
            db.Users.Any(user => user.Id == device.UserId));

    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string IssueSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
}
