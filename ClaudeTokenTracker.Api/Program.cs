using Microsoft.Extensions.Hosting.WindowsServices;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Endpoints;
using ClaudeTokenTracker.Api.Hubs;
using ClaudeTokenTracker.Api.Services;
using Microsoft.EntityFrameworkCore;
using Serilog;

// Bootstrap logger catches startup failures (e.g. bad config) before the host is built;
// AddSerilog below replaces it with the configured logger.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        // As a Windows Service the working directory is System32; read appsettings from the exe folder.
        ContentRootPath = WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : null,
    });

    builder.Host.UseWindowsService(o => o.ServiceName = "ClaudeTokenTracker");

    builder.Services.AddSerilog((services, lc) => lc
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console()
        // ContentRoot is the exe folder when running as a Windows Service (CWD would be System32).
        .WriteTo.File(
            Path.Combine(builder.Environment.ContentRootPath, "logs", "tracker-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14));

    builder.Services.AddDbContext<UsageDbContext>(o =>
        o.UseSqlServer(builder.Configuration.GetConnectionString("Usage")));
    builder.Services.AddSignalR();

    // The UI is a separate site (ClaudeTokenTracker-Frontend). SignalR sends credentials, so origins must be listed.
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    if (origins.Length == 0) throw new InvalidOperationException("Cors:AllowedOrigins must list the UI's origin(s).");
    builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
        p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));
    builder.Services.AddSingleton<TranscriptIngestor>();
    builder.Services.AddSingleton<TranscriptWatcherService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TranscriptWatcherService>());
    builder.Services.ConfigureHttpJsonOptions(o =>
        o.SerializerOptions.Converters.Add(new UtcDateTimeConverter()));

    var app = builder.Build();

    using (var scope = app.Services.CreateScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<UsageDbContext>();
        await db.Database.MigrateAsync();

        // One-off: dotnet run -- --import-sqlite <path to old usage.db>
        var i = Array.IndexOf(args, "--import-sqlite");
        if (i >= 0 && i + 1 < args.Length)
        {
            var (read, added) = await SqliteImporter.ImportAsync(args[i + 1], db);
            Console.WriteLine($"Imported {added} new of {read} rows from {args[i + 1]}");
            return;
        }
    }

    app.UseCors();
    app.MapUsageApi();
    app.MapHub<UsageHub>("/hubs/usage");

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
