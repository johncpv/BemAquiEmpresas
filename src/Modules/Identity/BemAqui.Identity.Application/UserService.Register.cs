using BemAqui.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace BemAqui.Identity.Application;

/// <summary>Registro profissional do usuário (CFG-03a, S-6): só quem administra usuários grava; vazio apaga.</summary>
public sealed record SetProfessionalRegisterRequest(string? ProfessionalRegister);

public sealed partial class UserService
{
    public const int ProfessionalRegisterMax = 40;

    /// <summary>
    /// Grava o registro profissional (CREA, CFT e afins) do usuário, que o memorial de cálculo copia na validação (S-6). Texto de uma linha, até 40
    /// caracteres; vazio apaga. Usuário anonimizado ou de operação não recebe registro. A troca vai para a auditoria do usuário (dado pessoal, mascarado).
    /// </summary>
    public async Task<Result> SetProfessionalRegisterAsync(Guid userId, SetProfessionalRegisterRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Error.NotFound(Error.Codes.NotFound, "Usuário não encontrado.");
        }

        if (user.AnonymizedAt is not null || user.IsOperationUser)
        {
            return Error.Conflict("user_register_not_allowed", "Este usuário não recebe registro profissional.");
        }

        var value = string.IsNullOrWhiteSpace(request.ProfessionalRegister) ? null : request.ProfessionalRegister.Trim();
        if (value is not null && (value.Length > ProfessionalRegisterMax || value.Any(char.IsControl)))
        {
            const string message = "Informe o registro profissional com até 40 caracteres, numa linha só.";
            return Error.Validation("validation", message, new Dictionary<string, string[]> { ["professionalRegister"] = [message] });
        }

        user.ProfessionalRegister = value;
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
