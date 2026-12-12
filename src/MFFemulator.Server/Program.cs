using MFFemulator.Game.Accounts;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Content;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MFFemulator.Server.Protocol;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://127.0.0.1:5080");

var dataDirectory = Path.GetFullPath(
    builder.Configuration["MFF:DataDirectory"] ?? "runtime", builder.Environment.ContentRootPath);
Directory.CreateDirectory(dataDirectory);
var templatePath = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "starter-template.json");
var template = StarterTemplateLoader.Load(templatePath);
builder.Services.AddSingleton(template);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContextFactory<GameDbContext>(options => options.UseSqlite(
    new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(dataDirectory, "mff.db"), ForeignKeys = true
    }.ToString()));
builder.Services.AddSingleton(service => new AccountAdministration(
    service.GetRequiredService<IDbContextFactory<GameDbContext>>(),
    template, service.GetRequiredService<TimeProvider>(), Path.Combine(dataDirectory, "backups")));
builder.Services.AddSingleton<IAccountAdministration>(service => service.GetRequiredService<AccountAdministration>());
builder.Services.AddRazorPages();
builder.Services.AddSingleton<MffPacketCodec>();
builder.Services.AddSingleton(new StartupResponses(
    Path.Combine(AppContext.BaseDirectory, "content", "12.4.1", "startup-responses.json")));
builder.Services.AddSingleton<LoginResponses>();

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<GameDbContext>>().CreateDbContextAsync();
    await using (db)
    {
        await db.Database.MigrateAsync();
        if (!await db.ServerStates.AnyAsync())
        {
            db.ServerStates.Add(new ServerState());
            await db.SaveChangesAsync();
        }
    }
}

app.UseExceptionHandler("/Error");
app.UseStaticFiles();
app.MapRazorPages();
app.MapGameEndpoints();
app.MapGet("/health", () => Results.Ok(new { status = "running", clientVersion = "12.4.1" }));
app.Run();

public partial class Program;
