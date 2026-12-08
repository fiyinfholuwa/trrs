using System.Security.Claims;
using Trrs.Api.Data;
using Trrs.Api.Services;
using Trrs.Core;

namespace Trrs.Api.Endpoints;

public sealed record LoginRequest(string Username, string Password);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record CreateUserRequest(string Username, string FullName, string Role, string Password);
public sealed record UpdateUserRequest(string? FullName, string? Role, bool? IsActive, string? Password);

public static class AuthEndpoints
{
    static readonly string[] ValidRoles = { Roles.Admin, Roles.Analyst, Roles.Viewer };

    public static void MapAuthEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/auth");

        g.MapPost("/login", async (LoginRequest q, Db db, TokenService tokens) =>
        {
            var u = await db.RowAsync("SELECT id, username, full_name, role, password_hash, is_active FROM users WHERE username=@u", new { u = q.Username });
            if (u is null || !(bool)u["isActive"]! || !PasswordHasher.Verify(q.Password ?? "", (string)u["passwordHash"]!))
                return Results.Json(new { error = "Wrong username or password" }, statusCode: 401);
            var token = tokens.Issue(Convert.ToInt32(u["id"]), (string)u["username"]!, (string)u["fullName"]!, (string)u["role"]!);
            await db.ExecAsync("INSERT INTO audit_logs (at, actor, action, detail) VALUES (NOW(), @u, 'LOGIN', 'api')", new { u = q.Username });
            return Results.Ok(new { token, expiresInHours = tokens.Lifetime.TotalHours,
                user = new { id = u["id"], username = u["username"], fullName = u["fullName"], role = u["role"] } });
        }).AllowAnonymous();

        g.MapGet("/me", (ClaimsPrincipal p) => Results.Ok(new
        {
            id = int.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!), username = p.User(),
            fullName = p.FindFirstValue("full_name"), role = p.FindFirstValue(ClaimTypes.Role)
        }));

        g.MapPost("/change-password", async (ChangePasswordRequest q, ClaimsPrincipal p, Db db) =>
        {
            if ((q.NewPassword ?? "").Length < 8) throw new ArgumentException("The new password must be at least 8 characters");
            var hash = await db.ScalarAsync<string>("SELECT password_hash FROM users WHERE username=@u", new { u = p.User() });
            if (hash is null || !PasswordHasher.Verify(q.CurrentPassword ?? "", hash)) return Results.Json(new { error = "Current password is wrong" }, statusCode: 400);
            await db.ExecAsync("UPDATE users SET password_hash=@h WHERE username=@u", new { h = PasswordHasher.Hash(q.NewPassword!), u = p.User() });
            return Results.NoContent();
        });

        var users = app.MapGroup("/api/users").RequireAuthorization(Roles.CanAdmin);
        users.MapGet("/", async (Db db) => Results.Ok(await db.RowsAsync("SELECT id, username, full_name, role, is_active, created_at FROM users ORDER BY id")));
        users.MapPost("/", async (CreateUserRequest q, Db db) =>
        {
            if (!ValidRoles.Contains(q.Role)) throw new ArgumentException($"role must be one of {string.Join(", ", ValidRoles)}");
            if (string.IsNullOrWhiteSpace(q.Username)) throw new ArgumentException("username is required");
            if ((q.Password ?? "").Length < 8) throw new ArgumentException("password must be at least 8 characters");
            if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM users WHERE username=@u", new { u = q.Username }) > 0)
                throw new ArgumentException("That username is taken");
            var id = await db.InsertAsync("INSERT INTO users (username, full_name, role, password_hash) VALUES (@u, @n, @r, @h)",
                new { u = q.Username.Trim(), n = q.FullName ?? q.Username, r = q.Role, h = PasswordHasher.Hash(q.Password!) });
            return Results.Created($"/api/users/{id}", new { id });
        });
        users.MapPut("/{id:int}", async (int id, UpdateUserRequest q, Db db) =>
        {
            if (q.Role is not null && !ValidRoles.Contains(q.Role)) throw new ArgumentException("invalid role");
            if (q.Password is not null && q.Password.Length < 8) throw new ArgumentException("password must be at least 8 characters");
            await db.ExecAsync("""
                UPDATE users SET full_name=COALESCE(@n, full_name), role=COALESCE(@r, role), is_active=COALESCE(@a, is_active),
                  password_hash=COALESCE(@h, password_hash) WHERE id=@id
                """, new { n = q.FullName, r = q.Role, a = q.IsActive, h = q.Password is null ? null : PasswordHasher.Hash(q.Password), id });
            return Results.NoContent();
        });
    }
}

public static class MetaEndpoints
{
    public static void MapMetaEndpoints(this WebApplication app)
    {
        app.MapGet("/api/meta", () => Results.Ok(new
        {
            facts = RuleCatalogue.Facts, operators = RuleCatalogue.Operators, actions = RuleCatalogue.Actions,
            settingTokens = typeof(EngineSettings).GetProperties().Select(p => "$" + p.Name),
            sweepable = ParameterPath.Sweepable.Append("dataset"),
            scenarios = Enum.GetNames<Scenario>(), channels = Enum.GetNames<Channel>(),
            delayProfiles = new[] { "fast", "normal", "slow", "very_slow" }.ToDictionary(n => n, DelayProfiles.ByName),
            defaults = new { engine = new EngineSettings(), runtime = new RuntimeConditions(), dataset = new DatasetConditions() },
            resolutions = ExceptionEndpoints.Resolutions
        }));
    }
}
