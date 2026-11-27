using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

static class Accounts
{
    private static readonly PasswordHasher<string> Hasher = new();
    private const string Scheme = BearerTokenDefaults.AuthenticationScheme;

    public static void Configure(WebApplicationBuilder builder)
    {
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAuthentication(Scheme).AddBearerToken(Scheme,
            options => options.BearerTokenExpiration = TimeSpan.FromHours(2));
        builder.Services.AddAuthorization();
    }

    public static void MapLogin(WebApplication app, Database db) =>
        app.MapPost("/api/auth/login", (LoginRequest input) =>
        {
            var login = input.Login?.Trim();
            if (string.IsNullOrWhiteSpace(login) || string.IsNullOrEmpty(input.Password) || input.Password.Length > 128)
                return Results.Unauthorized();
            var user = db.Read(sql => sql.One("SELECT id, login, password_hash, role FROM users WHERE login_key = ?", Key(login)));
            if (user is null || Hasher.VerifyHashedPassword(user.Text("login"), user.Text("password_hash"), input.Password)
                == PasswordVerificationResult.Failed)
                return Results.Unauthorized();

            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, user.Int("id").ToString()),
                new Claim(ClaimTypes.Name, user.Text("login")), new Claim(ClaimTypes.Role, user.Text("role")) };
            return Results.SignIn(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)), authenticationScheme: Scheme);
        });

    public static int Id(ClaimsPrincipal user) => int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    public static string Key(string login) => login.ToUpperInvariant();
    public static string Hash(string login, string password) => Hasher.HashPassword(login, password);

    public static string Validate(string? login, string? password)
    {
        login = login?.Trim();
        if (login is null || login.Length is < 3 or > 40 || !login.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.'))
            throw new ApiError(400, "Логин должен содержать от 3 до 40 букв, цифр или символов _, -, .");
        if (password is null || password.Length is < 8 or > 128 || string.IsNullOrWhiteSpace(password))
            throw new ApiError(400, "Пароль должен содержать от 8 до 128 символов.");
        return login;
    }

    public static void Unique(Sqlite sql, string login)
    {
        if (sql.One("SELECT id FROM users WHERE login_key = ?", Key(login)) is not null)
            throw new ApiError(409, "Этот логин уже занят.");
    }

    public static void MapProfile(WebApplication app) =>
        app.MapGet("/api/auth/me", (ClaimsPrincipal user) => Results.Ok(new {
            id = Id(user), login = user.Identity!.Name, role = user.FindFirstValue(ClaimTypes.Role)
        })).RequireAuthorization();

    public static void HandleErrors(WebApplication app) => app.Use(async (context, next) =>
    {
        try { await next(context); }
        catch (ApiError error) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = error.Status;
            await context.Response.WriteAsJsonAsync(new { message = error.Message });
        }
    });
}

sealed class ApiError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

record LoginRequest(string? Login, string? Password);
