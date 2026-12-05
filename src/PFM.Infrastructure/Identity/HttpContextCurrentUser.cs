using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PFM.Application.Common;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Lê o usuário autenticado do HttpContext (claim NameIdentifier).
/// Retorna null sem HttpContext, sem autenticação ou com claim ausente/inválida.
/// </summary>
internal sealed class HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor) : ICurrentUser
{
    public Guid? UserId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var value = user.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(value, out var userId) && userId != Guid.Empty ? userId : null;
        }
    }
}
