using KhanLogistics.Bal;
using KhanLogistics.Dal;
using KhanLogistics.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OfficeOpenXml;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.UseIISIntegration(); // IIS Integration for deployment

// Add services to the container.
builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromMinutes(30);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});
builder.Services.AddTransient<ISrvUser, UserServices>();
builder.Services.AddTransient<IRepUser, RepUser>();

var connectionString = builder.Configuration.GetConnectionString("TransportEntity") 
    ?? @"Server=MUSAKHAN\SQLEXPRESS;Database=KhanLogistics_Dev;Trusted_Connection=True;TrustServerCertificate=True;";

Console.WriteLine($"[STARTUP INFO] Environment: {builder.Environment.EnvironmentName}");
Console.WriteLine($"[STARTUP INFO] Database Connection: {connectionString}");

if (builder.Environment.IsDevelopment() && !connectionString.Contains("KhanLogistics_Dev"))
{
    throw new InvalidOperationException("CRITICAL SAFETY HALT: Development environment must connect exclusively to KhanLogistics_Dev!");
}

if (builder.Environment.IsEnvironment("QA") && !connectionString.Contains("KhanLogistics_QA"))
{
    throw new InvalidOperationException("CRITICAL SAFETY HALT: QA environment must connect exclusively to KhanLogistics_QA!");
}

builder.Services.AddDbContext<TransportMgmtContext>(options =>
{
    options.UseSqlServer(connectionString,
    sqlServerOptionsAction: sqlOptions =>
    {
        sqlOptions.EnableRetryOnFailure(maxRetryCount: 5,
            maxRetryDelay: TimeSpan.FromSeconds(30),
            errorNumbersToAdd: null);
        sqlOptions.CommandTimeout(120);
    });
});

// EPPlus license setup
ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

var app = builder.Build();

app.UseDeveloperExceptionPage();

// HTTPS Redirection disabled for local HTTP testing on custom ports
// app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseRouting();
app.UseSession();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Users}/{action=Login}/{id?}");

app.Run();