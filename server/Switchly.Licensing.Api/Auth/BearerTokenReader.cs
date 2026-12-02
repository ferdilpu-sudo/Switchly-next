namespace Switchly.Licensing.Api.Auth;

internal static class BearerTokenReader
{
    internal static string? Read(HttpContext context)
    {
        var header = context.Request.Headers["Authorization"].ToString();
        if (!header.StartsWith(
                "Bearer ",
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = header[7..].Trim();
        return string.IsNullOrWhiteSpace(token)
            ? null
            : token;
    }
}
