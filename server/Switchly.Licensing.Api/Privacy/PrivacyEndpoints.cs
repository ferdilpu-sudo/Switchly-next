namespace Switchly.Licensing.Api.Privacy;

public static class PrivacyEndpoints
{
    public static IEndpointRouteBuilder MapPrivacyEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/privacy", (
            IWebHostEnvironment environment) =>
        {
            var path = Path.Combine(
                environment.ContentRootPath,
                "Privacy",
                "privacy.html");

            return File.Exists(path)
                ? Results.File(
                    path,
                    contentType: "text/html; charset=utf-8")
                : Results.Problem(
                    "Privacy policy content is unavailable.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        });

        return endpoints;
    }
}
