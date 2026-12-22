using Microsoft.Extensions.Hosting.WindowsServices;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Endpoints;
using ClaudeTokenTracker.Api.Hubs;
using ClaudeTokenTracker.Api.Services;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
    });

    builder.Host.UseWindowsService(o => o.ServiceName = "ClaudeTokenTracker");

    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console());

    builder.Services.AddDbContext<UsageDbContext>(o =>
        o.UseSqlServer(builder.Configuration.GetConnectionString("Usage")));
    builder.Services.AddSignalR();
    builder.Services.AddOpenApi();

    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length == 0) throw new InvalidOperationException("Cors:AllowedOrigins must list the UI's origin(s).");
    builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
        p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
    builder.Services.AddHostedService<DatabaseMigrationService>();
    builder.Services.AddSingleton<TranscriptIngestor>();
    builder.Services.AddSingleton<TranscriptWatcherService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TranscriptWatcherService>());
    builder.Services.AddHostedService<RetentionService>();
    builder.Services.ConfigureHttpJsonOptions(o =>
        o.SerializerOptions.Converters.Add(new UtcDateTimeConverter()));

    var app = builder.Build();

    var i = Array.IndexOf(args, "--import-sqlite");
    if (i >= 0)
    {
        if (i + 2 >= args.Length)
        {
            Console.WriteLine("Usage: --import-sqlite <path to usage.db> <watch folder of the transcripts>");
            return;
        }
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
        await db.Database.MigrateAsync();
        var (read, added) = await SqliteImporter.ImportAsync(args[i + 1], args[i + 2], db);
        Console.WriteLine($"Imported {added} new of {read} rows from {args[i + 1]}");
        return;
    }

    app.UseCors();
    app.MapUsageApi();
    app.MapHub<UsageHub>("/hubs/usage");

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
        app.MapScalarApiReference();
    }

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Host terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
