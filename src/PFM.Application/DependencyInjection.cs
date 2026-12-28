using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.Budgets;
using PFM.Application.Categories;
using PFM.Application.CreditCards;
using PFM.Application.Dashboard;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.Recurrences;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Application.Transactions;

namespace PFM.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);
        services.AddScoped<FinancialSourceService>();
        services.AddScoped<CategoryService>();
        services.AddScoped<TransactionService>();
        services.AddScoped<MonthlySummaryService>();
        services.AddScoped<ExpenseReportService>();
        services.AddScoped<NetWorthService>();
        services.AddScoped<RecurrenceService>();
        services.AddScoped<CreditCardService>();
        services.AddScoped<CardPurchaseService>();
        services.AddScoped<CardInvoiceService>();
        services.AddScoped<InstallmentPlanService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<SavingsBoxService>();
        services.AddScoped<DashboardService>();

        return services;
    }
}
