using System.Net;
using System.Text.RegularExpressions;
using MFFemulator.Game.Accounts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class AdministrationWebTests
{
    [Fact]
    public async Task RealFormsSupportCreateRenameSelectAndConfirmedReset()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-web-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var factory = new TestServer(directory);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
            var html = await client.GetStringAsync("/");
            Assert.Contains("12.4.1", html);
            using var unprotected = await client.PostAsync("/?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["label"] = "Missing token"
            }));
            Assert.Equal(HttpStatusCode.BadRequest, unprotected.StatusCode);
            await PostAsync(client, html, "Create", new() { ["label"] = "账号 A" });
            html = await client.GetStringAsync("/");
            await PostAsync(client, html, "Create", new() { ["label"] = "账号 B" });
            var administration = factory.Services.GetRequiredService<IAccountAdministration>();
            var accounts = await administration.ListAsync();
            Assert.Equal(2, accounts.Count);
            var a = accounts[0].Id.ToString();
            var b = accounts[1].Id.ToString();
            html = await client.GetStringAsync("/");
            await PostAsync(client, html, "Rename", new() { ["accountId"] = a, ["label"] = "重命名" });
            await PostAsync(client, html, "Select", new() { ["accountId"] = b });
            await PostAsync(client, html, "Reset", new() { ["accountId"] = a }, HttpStatusCode.OK);
            Assert.Equal(0, (await administration.ListAsync())[0].Generation);
            await PostAsync(client, html, "Reset", new() { ["accountId"] = a, ["confirmed"] = "true" });
            accounts = await administration.ListAsync();
            Assert.Equal("重命名", accounts[0].Label);
            Assert.Equal(1, accounts[0].Generation);
            Assert.True(accounts[1].IsSelected);
            Assert.Single(Directory.GetFiles(Path.Combine(directory, "backups"), "*.db"));
            await PostAsync(client, html, "Create", new() { ["label"] = "  " }, HttpStatusCode.OK);
            Assert.Equal(2, (await administration.ListAsync()).Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task PostAsync(HttpClient client, string html, string handler,
        Dictionary<string, string> fields, HttpStatusCode expected = HttpStatusCode.Redirect)
    {
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(token.Success);
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(token.Groups[1].Value);
        using var response = await client.PostAsync($"/?handler={handler}", new FormUrlEncodedContent(fields));
        Assert.Equal(expected, response.StatusCode);
    }

    private sealed class TestServer(string directory) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", directory);
    }
}
