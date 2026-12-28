using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Module.Identity.Services;

public sealed class Argon2idPasswordHasher : IPasswordHasher<ApplicationUser>
{
    private const int Memory = 19456;
    public string HashPassword(ApplicationUser user, string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (password.Length > 1024) throw new ArgumentException("Password is too long.");
        var salt = RandomNumberGenerator.GetBytes(16);
        return $"$argon2id$v=19$m={Memory},t=2,p=1${Convert.ToBase64String(salt)}${Convert.ToBase64String(Derive(password, salt))}";
    }

    public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
    {
        if (providedPassword is null || providedPassword.Length > 1024 || hashedPassword is null) return PasswordVerificationResult.Failed;
        try
        {
            var parts = hashedPassword.Split('$');
            if (parts.Length != 6 || parts[1] != "argon2id" || parts[2] != "v=19" || parts[3] != $"m={Memory},t=2,p=1")
                return PasswordVerificationResult.Failed;
            var salt = Convert.FromBase64String(parts[4]);
            var expected = Convert.FromBase64String(parts[5]);
            if (salt.Length != 16 || expected.Length != 32) return PasswordVerificationResult.Failed;
            return CryptographicOperations.FixedTimeEquals(expected, Derive(providedPassword, salt))
                ? PasswordVerificationResult.Success : PasswordVerificationResult.Failed;
        }
        catch (FormatException) { return PasswordVerificationResult.Failed; }
    }
    private static byte[] Derive(string password, byte[] salt)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using var algorithm = new Argon2id(bytes) { Salt = salt, MemorySize = Memory, Iterations = 2, DegreeOfParallelism = 1 };
            return algorithm.GetBytes(32);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
