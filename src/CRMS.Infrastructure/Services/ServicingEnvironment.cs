using CRMS.Application.Servicing;
using Microsoft.Extensions.Configuration;

namespace CRMS.Infrastructure.Services;

/// <summary>
/// The environment name financial switches are approved for. Servicing:EnvironmentName when set
/// (TEST and production both run as "Production" to ASP.NET, so this is how they are told apart),
/// otherwise ASPNETCORE_ENVIRONMENT / DOTNET_ENVIRONMENT, otherwise "Production".
/// </summary>
public class ServicingEnvironment : IServicingEnvironment
{
    public ServicingEnvironment(IConfiguration configuration)
    {
        var configured = configuration["Servicing:EnvironmentName"];
        Name = !string.IsNullOrWhiteSpace(configured) ? configured.Trim()
            : configuration["ASPNETCORE_ENVIRONMENT"] is { Length: > 0 } aspnet ? aspnet
            : configuration["DOTNET_ENVIRONMENT"] is { Length: > 0 } dotnet ? dotnet
            : Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
              ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
              ?? "Production";
    }

    public ServicingEnvironment(string name) => Name = name;

    public string Name { get; }
}
