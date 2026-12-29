using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Outbox de e-mails. Não é <c>IUserOwned</c>: é uma tabela de sistema, lida pelo worker (sem usuário logado) e nunca exposta
/// na API nem no <c>IAppDbContext</c>. O <c>rowversion</c> impede dois workers de pegarem a mesma mensagem.
/// </summary>
internal sealed class EmailOutboxConfiguration : IEntityTypeConfiguration<EmailOutboxMessage>
{
    public void Configure(EntityTypeBuilder<EmailOutboxMessage> builder)
    {
        builder.ToTable("EmailOutbox");
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Recipient).IsRequired().HasMaxLength(EmailOutboxMessage.RecipientMaxLength);
        builder.Property(message => message.Purpose).IsRequired().HasMaxLength(EmailOutboxMessage.PurposeMaxLength);
        builder.Property(message => message.Status).IsRequired().HasConversion<string>().HasMaxLength(20);
        builder.Property(message => message.LastError).HasMaxLength(EmailOutboxMessage.LastErrorMaxLength);
        builder.Property(message => message.SecurityVersion).HasMaxLength(AccountSecurityVersion.Length);
        builder.Property<byte[]>("Version").IsRowVersion();

        // Usuário apagado: as mensagens dele (que têm o e-mail) vão junto.
        builder.HasOne<AppUser>().WithMany().HasForeignKey(message => message.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(message => new { message.Status, message.NextAttemptAt });
    }
}
