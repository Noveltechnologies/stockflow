using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Identity;
using StockFlow.Infrastructure.Persistence;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>Helpers for the administration tests: throw-away users (never touch seeded accounts' passwords), TOTP codes.</summary>
internal static class AdminTestKit
{
    public const string Password = DemoDataSeeder.DemoPassword;

    /// <summary>Creates an active user with the given role (and warehouses for scoped roles); returns its id and email.</summary>
    public static async Task<(Guid Id, string Email)> CreateUserAsync(StockFlowWebFactory factory, string role, params string[] warehouseCodes)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var email = $"t{Guid.NewGuid():N}"[..20] + "@test.local";
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = "Test " + role, IsActive = true };
        var created = await users.CreateAsync(user, Password);
        if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        if (warehouseCodes.Length > 0)
        {
            var db = factory.Db(scope);
            foreach (var w in db.Warehouses.Where(w => warehouseCodes.Contains(w.Code)).ToList())
                db.UserWarehouseAccesses.Add(new StockFlow.Domain.Identity.UserWarehouseAccess { UserId = user.Id, WarehouseId = w.WarehouseId });
            await db.SaveChangesAsync();
        }
        return (user.Id, email);
    }

    public static Task<HttpResponseMessage> SignInAsync(HttpClient client, string email, string password = Password) =>
        client.PostAsJsonAsync("/api/v1/auth/sign-in", new { email, password });

    /// <summary>RFC 6238 code (SHA-1, 30 s, 6 digits) for a base32 authenticator key, as an authenticator app computes it.</summary>
    public static string Totp(string base32Key, DateTimeOffset? at = null)
    {
        var key = Base32Decode(base32Key.Replace(" ", "").ToUpperInvariant());
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var counterBytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(counterBytes);
        var hash = HMACSHA1.HashData(key, counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("000000");
    }

    private static byte[] Base32Decode(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var output = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in input.TrimEnd('='))
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}
