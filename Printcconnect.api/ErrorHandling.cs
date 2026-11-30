using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api;

// Turns failures into clear HTTP answers instead of dropped requests or bare 500s:
//   TenantUnavailableException  -> 403 (suspended / unmapped company; unchanged behaviour)
//   database cannot be reached  -> 503 {"error":"DatabaseUnavailable","message":...}
//   anything else               -> 500 {"error":"ServerError","message":...,"traceId":...}
// Clients never receive stack traces, SQL text or connection details; the server log keeps the details
// (never request bodies, which can contain passwords). EF Core's own Connection/Query error logs are set to
// Critical in appsettings.json because this handler already logs each failure once.
public static class ErrorHandling
{
    // SQL Server errors that mean "the database/server is not reachable right now", not "the request was wrong".
    private static readonly HashSet<int> ConnectionErrors =
    [
        -2,      // timeout
        -1, 2, 53, 121, 233, 10053, 10054, 10060, 10061, 11001, // network / server not found / connection dropped
        50,      // LocalDB runtime error (instance could not start)
        4060,    // cannot open database (missing database or no access)
        18456,   // login failed
        40197, 40501, 40613, 49918, 49919, 49920 // Azure SQL service busy / unavailable
    ];

    public static WebApplication UseApiErrorHandling(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try { await next(); }
            catch (TenantUnavailableException ex) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsync(ex.Message);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The client disconnected; nothing to send.
            }
            catch (Exception ex) when (!context.Response.HasStarted && FindConnectionError(ex) is { } sql)
            {
                Logger(context).LogWarning("Database unavailable (SQL error {Number}) during {Method} {Path}: {Message}",
                    sql.Number, context.Request.Method, context.Request.Path, sql.Message);
                context.Response.Clear();
                await Results.Json(new
                {
                    error = "DatabaseUnavailable",
                    message = "The CRM database is not available right now. Check that SQL Server is running and the API " +
                              "is configured for the correct database, then try again.",
                    traceId = context.TraceIdentifier
                }, statusCode: StatusCodes.Status503ServiceUnavailable).ExecuteAsync(context);
            }
            catch (Exception ex) when (!context.Response.HasStarted)
            {
                Logger(context).LogError(ex, "Unhandled error during {Method} {Path} (trace {TraceId})",
                    context.Request.Method, context.Request.Path, context.TraceIdentifier);
                context.Response.Clear();
                await Results.Json(new
                {
                    error = "ServerError",
                    message = $"Something went wrong on the server. If it keeps happening, give the administrator this reference: {context.TraceIdentifier}",
                    traceId = context.TraceIdentifier
                }, statusCode: StatusCodes.Status500InternalServerError).ExecuteAsync(context);
            }
        });
        return app;
    }

    // EF wraps connection failures (e.g. "likely due to a transient failure"), so search the whole inner chain.
    internal static SqlException? FindConnectionError(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
            if (ex is SqlException sql && (ConnectionErrors.Contains(sql.Number) || sql.Errors.Cast<SqlError>().Any(e => ConnectionErrors.Contains(e.Number))))
                return sql;
        return null;
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Printcconnect.api.Errors");

    // After startup, check the master database once in the background and log a clear warning if it is missing,
    // unreachable or behind on migrations. Never blocks or stops the API.
    public static void ReportDatabaseStatusOnStart(this WebApplication app)
    {
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Printcconnect.api.Startup");
            try
            {
                using var scope = app.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MasterCrmDbContext>();
                var connection = db.Database.GetDbConnection();
                if (!await db.Database.CanConnectAsync())
                {
                    log.LogWarning("Master database '{Database}' on '{Server}' cannot be opened (missing, not migrated, or SQL Server not running). " +
                        "Logins and CRM requests will return 503 until it is available. Check ConnectionStrings:MasterCrm " +
                        "(environment variable ConnectionStrings__MasterCrm). In Visual Studio, the 'https (demo databases)' " +
                        "launch profile uses the local demo copy.", connection.Database, connection.DataSource);
                    return;
                }
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                if (pending.Count > 0)
                    log.LogWarning("Master database '{Database}' is missing {Count} migration(s): {Migrations}. Apply the reviewed DB_SCRIPTS before use.",
                        connection.Database, pending.Count, string.Join(", ", pending));
                else
                    log.LogInformation("Master database '{Database}' on '{Server}' is reachable and up to date.", connection.Database, connection.DataSource);
            }
            catch (Exception ex)
            {
                log.LogWarning("Could not check the master database at startup: {Message}", ex.Message);
            }
        }));
    }
}
