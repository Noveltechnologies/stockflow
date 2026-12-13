using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using StockFlow.Application.Common;

namespace StockFlow.Web.Mocks;

/// <summary>
/// People in the sample data. Mocks identify users by a deterministic id derived from the user name (email), so the
/// seeded documents' "created by Marcus Lee" matches the real demo user Marcus Lee when he signs in, and rules such
/// as no-self-approval behave as they will with the real services.
/// </summary>
public static class MockUsers
{
    public const string Marcus = "purchasing@stockflow.local";
    public const string Priya = "inventory@stockflow.local";
    public const string Tom = "warehouse@stockflow.local";
    public const string Lena = "warehouse2@stockflow.local";
    public const string Aisha = "sales@stockflow.local";
    public const string Alex = "admin@stockflow.local";
    public const string Victor = "viewer@stockflow.local";

    private static readonly ConcurrentDictionary<Guid, string> Names = new();

    static MockUsers()
    {
        Remember(Marcus, "Marcus Lee");
        Remember(Priya, "Priya Nair");
        Remember(Tom, "Tom Okafor");
        Remember(Lena, "Lena Brandt");
        Remember(Aisha, "Aisha Rahman");
        Remember(Alex, "Alex Morgan");
        Remember(Victor, "Victor Hale");
    }

    public static Guid IdFor(string userName)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(userName.Trim().ToLowerInvariant()));
        return new Guid(hash);
    }

    public static Guid Remember(string userName, string fullName)
    {
        var id = IdFor(userName);
        Names[id] = fullName;
        return id;
    }

    public static string NameOf(Guid? id) => id is { } g && Names.TryGetValue(g, out var n) ? n : id is null ? "" : "Unknown user";

    /// <summary>The signed-in user's mock id (remembering the display name).</summary>
    public static Guid Current(ICurrentUser user)
    {
        var userName = user.UserName ?? throw AppException.Unauthenticated();
        return Remember(userName, user.FullName ?? userName);
    }
}
