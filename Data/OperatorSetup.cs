using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HomelabOps.Data;

public sealed class OperatorSetup(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    IConfiguration configuration)
{
    public async Task<bool> IsAvailableAsync() =>
        await FindBootstrapUserAsync() is not null || !await users.Users.AnyAsync();

    public async Task<(ApplicationUser? User, IdentityResult Result)> CompleteAsync(
        string setupKey, string email, string password)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = await FindBootstrapUserAsync();
        IdentityResult result;

        if (user is null)
        {
            if (await users.Users.AnyAsync())
                return Failure("Setup has already been completed.");

            if (!Matches(setupKey, configuration["Operator:SetupKey"]))
                return Failure("The setup key is invalid or has not been configured.");

            user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
            result = await users.CreateAsync(user, password);
        }
        else
        {
            if (!Matches(setupKey, configuration["Operator:Password"]))
                return Failure("The setup key is invalid.");

            if (Matches(password, configuration["Operator:Password"]))
                return Failure("Choose a password different from the setup key.");

            user.UserName = email;
            user.Email = email;
            user.EmailConfirmed = true;
            result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), password);
        }

        if (!result.Succeeded)
            return (null, result);

        await transaction.CommitAsync();
        return (user, result);
    }

    private async Task<ApplicationUser?> FindBootstrapUserAsync()
    {
        var email = configuration["Operator:Email"];
        var password = configuration["Operator:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
            return null;

        var user = await users.FindByEmailAsync(email);
        return user is not null &&
            users.PasswordHasher.VerifyHashedPassword(user, user.PasswordHash ?? "", password) != PasswordVerificationResult.Failed
            ? user
            : null;
    }

    private static (ApplicationUser?, IdentityResult) Failure(string message) =>
        (null, IdentityResult.Failed(new IdentityError { Description = message }));

    private static bool Matches(string supplied, string? expected) =>
        !string.IsNullOrWhiteSpace(expected) && CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
