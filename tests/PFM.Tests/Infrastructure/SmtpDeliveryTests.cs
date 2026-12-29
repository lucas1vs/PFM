using System.Net;
using System.Net.Sockets;
using System.Text;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Email;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

/// <summary>O que o envio faz com as respostas do servidor SMTP, contra um servidor mínimo que só devolve o roteiro do teste.</summary>
public sealed class SmtpDeliveryTests
{
    [Fact]
    public async Task ServidorAceitaECaiAntesDoQuit_ContaComoEnviado()
    {
        // Se isto virasse falha, a Outbox enviaria o mesmo e-mail de novo.
        using var server = new ScriptedSmtpServer(closeAfterData: true);

        await Sender(server).SendAsync(AuthEmails.PasswordChanged("maria@example.com", "Maria") with { MessageId = "abc123" });

        Assert.Contains("Message-Id: <abc123@pfm.local>", await server.DataAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DestinatarioInexistente_EhRecusaDefinitiva_SemOTextoDoServidor()
    {
        using var server = new ScriptedSmtpServer(recipientReply: "550 maria@example.com nao existe");

        var ex = await Assert.ThrowsAsync<EmailRejectedException>(() =>
            Sender(server).SendAsync(AuthEmails.PasswordChanged("maria@example.com", "Maria")));

        Assert.Equal("SmtpCommandException 550 RecipientNotAccepted", ex.Message);
    }

    [Fact]
    public async Task CaixaOcupada_EhFalhaTransitoria()
    {
        using var server = new ScriptedSmtpServer(recipientReply: "450 tente mais tarde");

        var ex = await Assert.ThrowsAsync<MailKit.Net.Smtp.SmtpCommandException>(() =>
            Sender(server).SendAsync(AuthEmails.PasswordChanged("maria@example.com", "Maria")));

        Assert.Equal("SmtpCommandException 450 RecipientNotAccepted", EmailErrors.Describe(ex));
    }

    private static SmtpEmailSender Sender(ScriptedSmtpServer server) => new(Options.Create(new EmailOptions
    {
        From = "PFM <no-reply@pfm.local>",
        Smtp = new EmailOptions.SmtpSettings { Host = "127.0.0.1", Port = server.Port, Security = SecureSocketOptions.None, TimeoutSeconds = 5 },
    }), NullLogger<SmtpEmailSender>.Instance);

    private sealed class ScriptedSmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task<string> _conversation;

        public ScriptedSmtpServer(string recipientReply = "250 ok", bool closeAfterData = false)
        {
            _listener.Start();
            _conversation = ServeAsync(recipientReply, closeAfterData);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public Task<string> DataAsync() => _conversation.WaitAsync(TimeSpan.FromSeconds(10));

        public void Dispose() => _listener.Dispose();

        private async Task<string> ServeAsync(string recipientReply, bool closeAfterData)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            await using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            var data = new StringBuilder();
            await writer.WriteLineAsync("220 teste");
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 mande");
                    while (await reader.ReadLineAsync() is { } content && content != ".")
                    {
                        data.AppendLine(content);
                    }

                    await writer.WriteLineAsync("250 aceito");
                    if (closeAfterData)
                    {
                        return data.ToString();
                    }
                }
                else
                {
                    await writer.WriteLineAsync(line.StartsWith("RCPT", StringComparison.Ordinal) ? recipientReply
                        : line == "QUIT" ? "221 tchau" : "250 ok");
                }
            }

            return data.ToString();
        }
    }
}
