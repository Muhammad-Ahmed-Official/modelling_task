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

app.Run();
