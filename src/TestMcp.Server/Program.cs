using ModelContextProtocol.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithToolsFromAssembly();

var app = builder.Build();

// This non-browser demo rejects Origin-bearing calls rather than enabling CORS.
app.Use(async (context, next) =>
{
    if (context.Request.Headers.ContainsKey("Origin"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    await next(context);
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", dataSource = "mock" }));
app.MapMcp("/mcp");

app.Run();

public partial class Program;
