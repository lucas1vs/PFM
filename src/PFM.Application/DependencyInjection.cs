using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.FinancialSources;

namespace PFM.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);
        services.AddScoped<FinancialSourceService>();

        return services;
    }
}
