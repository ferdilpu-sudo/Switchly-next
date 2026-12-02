using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Switchly.Licensing.Api.Tests;

internal sealed class TestHostEnvironment : IHostEnvironment
{
    public string EnvironmentName { get; set; } = "Development";
    public string ApplicationName { get; set; } = "Switchly.Tests";
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public IFileProvider ContentRootFileProvider { get; set; } =
        new NullFileProvider();
}
