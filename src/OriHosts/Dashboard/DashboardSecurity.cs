using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;

namespace OriHosts.Dashboard;

/// <summary>
/// Keeps the dashboard to the person who started it. It listens on this machine only, but a web page open in the
/// same browser can still reach a local port, so every request must also:
/// name this machine in its Host header (a page that re-points its own domain here fails that);
/// carry the cookie set from the link the command printed for this run;
/// and, to change anything, be a POST from the dashboard's own page with a header no form can send.
/// </summary>
public sealed class DashboardSecurity
{
    public const string ActionHeader = "X-OriHosts";

    private readonly byte[] _token;

    public DashboardSecurity(string? token = null)
    {
        Token = token ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _token = Encoding.UTF8.GetBytes(Token);
    }

    public string Token { get; }

    private static string CookieName(int port) => $"orihosts-{port}";

    private static bool IsThisMachine(HostString host, int port) =>
        host.Port == port && host.Host is "localhost" or "127.0.0.1" or "[::1]";

    private bool Matches(string? candidate) =>
        candidate is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), _token);

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        HttpRequest request = context.Request;
        HttpResponse response = context.Response;
        int port = context.Connection.LocalPort;
        response.Headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.CacheControl = "no-store";

        if (!IsThisMachine(request.Host, port)) {
            await RefuseAsync(response, StatusCodes.Status400BadRequest, "This dashboard answers only as localhost.");
            return;
        }

        // The entry link: swap the token in the address for a cookie scripts cannot read, and drop it from the address.
        if (HttpMethods.IsGet(request.Method) && request.Path == "/" && request.Query.TryGetValue("token", out StringValues offered)) {
            if (!Matches(offered)) {
                await RefuseAsync(
                    response,
                    StatusCodes.Status401Unauthorized,
                    "That link is from an earlier run. Use the one 'orihosts dashboard' printed last.");
                return;
            }

            response.Cookies.Append(
                CookieName(port),
                Token,
                new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true });
            response.Redirect("/");
            return;
        }

        if (!Matches(request.Cookies[CookieName(port)])) {
            await RefuseAsync(
                response,
                StatusCodes.Status401Unauthorized,
                "Open the dashboard with the link 'orihosts dashboard' printed.");
            return;
        }

        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) {
            string origin = request.Headers.Origin.ToString();
            bool fromOwnPage = Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri) &&
                uri.Scheme == Uri.UriSchemeHttp &&
                IsThisMachine(new HostString(uri.Host.Contains(':') ? $"[{uri.Host}]" : uri.Host, uri.Port), port);
            if (!HttpMethods.IsPost(request.Method) || !fromOwnPage || request.Headers[ActionHeader] != "1") {
                await RefuseAsync(response, StatusCodes.Status403Forbidden, "Changes are accepted only from the dashboard's own page.");
                return;
            }
        }

        await next(context);
    }

    private static Task RefuseAsync(HttpResponse response, int status, string message)
    {
        response.StatusCode = status;
        response.ContentType = "text/plain; charset=utf-8";
        return response.WriteAsync(message);
    }
}
