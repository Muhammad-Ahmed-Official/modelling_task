using System.Text.Json;
using QueueApp.Core;
using QueueApp.Components;

var builder = WebApplication.CreateBuilder(args);

// Blazor UI (server-side interactive: all UI logic runs in C# on the server)
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Per-circuit (per browser tab) state shared by the calculator and simulator pages
builder.Services.AddScoped<QueueForm>();
builder.Services.AddScoped<SimState>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// JSON API (same contract as before) — optional, the UI calls QueueCalculator directly.
app.MapPost("/api/calculate", async (HttpRequest req, ILogger<Program> log) =>
{
    JsonElement body;
    try
    {
        using var doc = await JsonDocument.ParseAsync(req.Body);
        body = doc.RootElement.Clone();
    }
    catch (JsonException)
    {
        return Results.Json(new { ok = false, error = "Input is not valid JSON" }, statusCode: 400);
    }

    try
    {
        var result = QueueCalculator.Run(body);
        // ok:false here means the system is unstable (ρ >= 1)
        return Results.Json(result, statusCode: result.Ok ? 200 : 400);
    }
    catch (InputException e)
    {
        return Results.Json(new { ok = false, error = e.Message }, statusCode: 400);
    }
    catch (Exception e)
    {
        log.LogError(e, "calculate failed");
        return Results.Json(new { ok = false, error = "Internal error: " + e.Message }, statusCode: 500);
    }
}).DisableAntiforgery();

app.Run();
