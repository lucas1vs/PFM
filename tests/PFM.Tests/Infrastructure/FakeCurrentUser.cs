using PFM.Application.Common;

namespace PFM.Tests.Infrastructure;

/// <summary>Usuário atual controlado pelo teste (simula usuário A, B ou anônimo).</summary>
internal sealed class FakeCurrentUser(Guid? userId = null) : ICurrentUser
{
    public Guid? UserId { get; set; } = userId;
}
