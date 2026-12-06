using System.Net.Http.Json;
using System.Text.Json;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Email;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Envio real por SMTP (MailKit) para um Mailpit descartável (Testcontainers), conferido pela API do Mailpit.
/// </summary>
public sealed class SmtpEmailSenderTests : IAsyncLifetime
{
    private const int SmtpPort = 1025;
    private const int WebPort = 8025;

    private readonly IContainer _mailpit = new ContainerBuilder("axllent/mailpit:latest")
        .WithPortBinding(SmtpPort, assignRandomHostPort: true)
        .WithPortBinding(WebPort, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(WebPort).ForPath("/api/v1/info")))
        .Build();

    public Task InitializeAsync() => _mailpit.StartAsync();

    public Task DisposeAsync() => _mailpit.DisposeAsync().AsTask();

    [Fact]
    public async Task Envia_CodigoDeLogin_ComTextoEHtmlEscapado()
    {
        var sender = new SmtpEmailSender(Options.Create(new EmailOptions
        {
            From = "PFM <no-reply@pfm.local>",
            Smtp = new EmailOptions.SmtpSettings
            {
                Host = _mailpit.Hostname,
                Port = _mailpit.GetMappedPublicPort(SmtpPort),
                Security = SecureSocketOptions.None,
            },
        }), NullLogger<SmtpEmailSender>.Instance);

        await sender.SendAsync(AuthEmails.LoginCode("maria@example.com", "Maria <script>", "482913"));

        using var http = new HttpClient { BaseAddress = new Uri($"http://{_mailpit.Hostname}:{_mailpit.GetMappedPublicPort(WebPort)}") };
        using var list = JsonDocument.Parse(await http.GetStringAsync("/api/v1/messages"));
        var summary = Assert.Single(list.RootElement.GetProperty("messages").EnumerateArray());
        Assert.Equal("Seu código de acesso ao PFM", summary.GetProperty("Subject").GetString());
        Assert.Equal("maria@example.com", summary.GetProperty("To")[0].GetProperty("Address").GetString());
        Assert.Equal("no-reply@pfm.local", summary.GetProperty("From").GetProperty("Address").GetString());

        var id = summary.GetProperty("ID").GetString();
        using var message = JsonDocument.Parse(await http.GetStringAsync($"/api/v1/message/{id}"));
        var text = message.RootElement.GetProperty("Text").GetString()!;
        var html = message.RootElement.GetProperty("HTML").GetString()!;
        Assert.Contains("482913", text);
        Assert.Contains("Olá, Maria <script>!", text);
        Assert.Contains("482913", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task ServidorQueNaoResponde_FalhaPorTimeoutEmVezDeTravar()
    {
        // Aceita a conexão TCP e nunca manda a saudação SMTP (servidor travado ou lento).
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        var accept = silent.AcceptTcpClientAsync();

        var sender = new SmtpEmailSender(Options.Create(new EmailOptions
        {
            From = "PFM <no-reply@pfm.local>",
            Smtp = new EmailOptions.SmtpSettings
            {
                Host = "127.0.0.1",
                Port = port,
                Security = SecureSocketOptions.None,
                TimeoutSeconds = 1,
            },
        }), NullLogger<SmtpEmailSender>.Instance);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            sender.SendAsync(AuthEmails.LoginCode("maria@example.com", "Maria", "123456")));
        stopwatch.Stop();

        Assert.IsType<TimeoutException>(ex, exactMatch: false);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(10));
        (await accept).Dispose();
    }

    [Fact]
    public async Task SemConfiguracao_FalhaComMensagemClara()
    {
        var sender = new SmtpEmailSender(Options.Create(new EmailOptions()), NullLogger<SmtpEmailSender>.Instance);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(AuthEmails.LoginCode("maria@example.com", "Maria", "123456")));
        Assert.Contains("Email:Smtp:Host", ex.Message);
    }
}
