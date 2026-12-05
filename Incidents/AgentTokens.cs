using System.Security.Cryptography;
using System.Text;
using HomelabOps.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Incidents;

public sealed class AgentCredential
{
    public required string Name { get; init; }
    public required string TokenHash { get; set; }
    public bool Revoked { get; set; }
}

public sealed record AgentTokenInfo(string Name, bool Revoked);
public sealed record IssuedAgentToken(string Name, string Token);

public sealed class AgentTokens(IDbContextFactory<ApplicationDbContext> contexts)
{
    public async Task<List<AgentTokenInfo>> ListAsync()
    {
        await using var db = await contexts.CreateDbContextAsync();
        return await db.AgentCredentials.OrderBy(agent => agent.Name)
            .Select(agent => new AgentTokenInfo(agent.Name, agent.Revoked)).ToListAsync();
    }

    public async Task<string?> AuthenticateAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length < 32)
            return null;

        var hash = Hash(token);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await db.AgentCredentials.Where(agent => !agent.Revoked && agent.TokenHash == hash)
            .Select(agent => agent.Name).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IssuedAgentToken> CreateAsync(string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new JournalException("Enter a name between 1 and 80 characters.");

        var token = GenerateToken();
        await using var db = await contexts.CreateDbContextAsync();
        db.AgentCredentials.Add(new AgentCredential { Name = name, TokenHash = Hash(token) });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 })
        {
            throw new JournalException("A token with this name already exists. Rotate it to issue a new token.");
        }

        return new IssuedAgentToken(name, token);
    }

    public async Task<IssuedAgentToken> RotateAsync(string name)
    {
        var token = GenerateToken();
        var hash = Hash(token);
        await using var db = await contexts.CreateDbContextAsync();
        var updated = await db.AgentCredentials.Where(agent => agent.Name == name)
            .ExecuteUpdateAsync(setters => setters.SetProperty(agent => agent.TokenHash, hash)
                .SetProperty(agent => agent.Revoked, false));
        if (updated == 0)
            throw new JournalException("This token no longer exists.");

        return new IssuedAgentToken(name, token);
    }

    public async Task RevokeAsync(string name)
    {
        await using var db = await contexts.CreateDbContextAsync();
        await db.AgentCredentials.Where(agent => agent.Name == name)
            .ExecuteUpdateAsync(setters => setters.SetProperty(agent => agent.Revoked, true));
    }

    public async Task ImportConfiguredTokensAsync(IConfiguration configuration)
    {
        await using var db = await contexts.CreateDbContextAsync();
        foreach (var agent in configuration.GetSection("Agents").GetChildren())
        {
            if (agent.Value is not { Length: >= 32 } token)
                continue;

            var hash = Hash(token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO AgentCredentials (Name, TokenHash, Revoked)
                VALUES ({agent.Key}, {hash}, 0)
                ON CONFLICT DO NOTHING
                """);
        }
    }

    private static string GenerateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
