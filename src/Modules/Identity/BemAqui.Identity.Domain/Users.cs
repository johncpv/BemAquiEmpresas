using BemAqui.SharedKernel;

namespace BemAqui.Identity.Domain;

public enum UserStatus
{
    Invited,
    Active,
    Inactive,
}

/// <summary>Usuário do tenant (<c>identity.users</c>). Desativar não apaga: preserva o histórico (SEC-4).</summary>
public sealed class User : Entity, IAuditable
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    [PersonalData]
    public string Name { get; set; } = string.Empty;

    [PersonalData]
    public required string Email { get; init; }

    /// <summary>E-mail em minúsculas, para busca e unicidade.</summary>
    public required string NormalizedEmail { get; init; }

    [ProtectedSecret]
    public string? PasswordHash { get; private set; }

    /// <summary>Muda a cada evento que deve derrubar sessões (senha, desativação, 2FA): vai no token como <c>sstamp</c>.</summary>
    [ProtectedSecret]
    public string SecurityStamp { get; private set; } = NewStamp();

    public UserStatus Status { get; private set; } = UserStatus.Invited;

    public int AccessFailedCount { get; private set; }

    public DateTimeOffset? LockoutEnd { get; private set; }

    public DateTimeOffset? LastLoginAt { get; private set; }

    public bool TotpEnabled { get; set; }

    /// <summary>Funcionário ligado ao usuário (CAD-04b CA 19): só o id de <c>hr.employees</c>; no máximo um por usuário.</summary>
    public Guid? EmployeeId { get; set; }

    /// <summary>
    /// Registro profissional (CREA, CFT e afins; CFG-03a, S-6), até 40 caracteres, gravado por quem administra usuários. O memorial de cálculo copia o valor
    /// na validação e mantém a cópia; a anonimização do usuário apaga este campo.
    /// </summary>
    [PersonalData]
    public string? ProfessionalRegister { get; set; }

    /// <summary>Versão das permissões (ADR 0008): sobe quando grupos, vínculos ou situação mudam; entra na chave do cache.</summary>
    public int PermVersion { get; private set; }

    /// <summary>Segredo TOTP cifrado (<c>SecretKind.TotpSecret</c>); existe desde o início da ativação, nunca volta para o cliente.</summary>
    [ProtectedSecret]
    public string? TotpSecretCipher { get; private set; }

    /// <summary>Último intervalo de 30 s aceito: um código do mesmo intervalo (ou anterior) é recusado (anti-replay).</summary>
    public long? TotpLastStep { get; private set; }

    /// <summary>
    /// Usuário de operação (ADR 0049, PDV-01 CA 12): sem e-mail de verdade, sem senha, sem 2FA; só entra por PIN em aparelho de caixa registrado de uma
    /// das lojas dele e nunca acessa a retaguarda. O e-mail guardado é técnico (<see cref="OperationEmail"/>), nunca exibido nem usado.
    /// </summary>
    public bool IsOperationUser { get; private set; }

    /// <summary>Lojas onde o usuário de operação trabalha (ids de <c>pos.stores</c>, sem FK: outro módulo). Vazio no usuário completo.</summary>
    public List<Guid> OperationStoreIds { get; private set; } = [];

    /// <summary>Domínio reservado (RFC 2606) do e-mail técnico do usuário de operação: a coluna é obrigatória e única, mas nada é enviado.</summary>
    public const string OperationEmailDomain = "operacao.invalid";

    public static string OperationEmail(Guid id) => $"operacao.{id:N}@{OperationEmailDomain}";

    /// <summary>Cria o usuário de operação já ativo (não há convite nem senha): nome, lojas e, opcionalmente, o funcionário.</summary>
    public static User CreateOperation(string name, IReadOnlyCollection<Guid> storeIds, Guid? employeeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(storeIds);
        var id = Guid.CreateVersion7();
        var email = OperationEmail(id);
        return new User
        {
            Id = id,
            Email = email,
            NormalizedEmail = email,
            Name = name.Trim(),
            IsOperationUser = true,
            Status = UserStatus.Active,
            EmployeeId = employeeId,
            OperationStoreIds = storeIds.Distinct().ToList(),
        };
    }

    /// <summary>Troca as lojas do usuário de operação (a sessão por PIN numa loja que saiu cai no próximo request).</summary>
    public void SetOperationStores(IReadOnlyCollection<Guid> storeIds)
    {
        ArgumentNullException.ThrowIfNull(storeIds);
        if (!IsOperationUser)
        {
            throw new InvalidOperationException("Só o usuário de operação tem lojas.");
        }

        OperationStoreIds = storeIds.Distinct().ToList();
        PermVersion++;
    }

    public static User Invite(string email, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        var trimmed = email.Trim();
        return new User { Email = trimmed, NormalizedEmail = Normalize(trimmed), Name = name ?? string.Empty };
    }

    public static string Normalize(string email)
    {
        ArgumentNullException.ThrowIfNull(email);
        return email.Trim().ToLowerInvariant();
    }

    public bool IsLockedOut(DateTimeOffset now) => LockoutEnd is { } end && end > now;

    public void SetPassword(string hash)
    {
        PasswordHash = hash;
        RotateSecurityStamp();
    }

    public void Activate()
    {
        Status = UserStatus.Active;
        PermVersion++;
        RotateSecurityStamp();
    }

    public void Deactivate()
    {
        Status = UserStatus.Inactive;
        PermVersion++;
        RotateSecurityStamp();
    }

    /// <summary>Senha errada: na 5ª seguida, bloqueia por 15 min (FND-04 CA 9). Devolve true se bloqueou agora.</summary>
    public bool RegisterFailedLogin(DateTimeOffset now)
    {
        AccessFailedCount++;
        if (AccessFailedCount < MaxFailedAttempts)
        {
            return false;
        }

        LockoutEnd = now + LockoutDuration;
        AccessFailedCount = 0;
        return true;
    }

    /// <summary>Senha certa, mas ainda falta o 2FA: zera as falhas sem contar como entrada.</summary>
    public void RegisterPasswordVerified()
    {
        AccessFailedCount = 0;
        LockoutEnd = null;
    }

    public void RegisterSuccessfulLogin(DateTimeOffset now)
    {
        AccessFailedCount = 0;
        LockoutEnd = null;
        LastLoginAt = now;
    }

    /// <summary>Começa (ou recomeça) a ativação: o 2FA só liga em <see cref="EnableTotp"/>.</summary>
    public void BeginTotpSetup(string secretCipher)
    {
        if (TotpEnabled)
        {
            throw new InvalidOperationException("O 2FA já está ativo.");
        }

        TotpSecretCipher = secretCipher;
        TotpLastStep = null;
    }

    public void EnableTotp(long acceptedStep)
    {
        TotpEnabled = true;
        TotpLastStep = acceptedStep;
        RotateSecurityStamp();
    }

    public void DisableTotp()
    {
        TotpEnabled = false;
        TotpSecretCipher = null;
        TotpLastStep = null;
        RotateSecurityStamp();
    }

    /// <summary>Usuário anonimizado a pedido do titular (LGPD-01b CA 4): bloqueado, com o nome e o e-mail trocados pelo marcador.</summary>
    public DateTimeOffset? AnonymizedAt { get; private set; }

    /// <summary>Número do pedido do titular que anonimizou.</summary>
    public string? AnonymizationRequest { get; private set; }

    /// <summary>
    /// Anonimiza (LGPD-01b CA 4): nome pelo marcador, sem senha, sem 2FA, sem vínculo com funcionário, desativado (as sessões caem pela troca
    /// do <c>sstamp</c>). O e-mail (obrigatório e único) é trocado por quem chama, com o endereço <c>.invalid</c>. Idempotente.
    /// </summary>
    public void Anonymize(string marker, string requestNumber, DateTimeOffset at)
    {
        Name = marker;
        PasswordHash = null;
        TotpEnabled = false;
        TotpSecretCipher = null;
        TotpLastStep = null;
        EmployeeId = null;
        ProfessionalRegister = null;
        AccessFailedCount = 0;
        LockoutEnd = null;
        if (Status != UserStatus.Inactive || AnonymizedAt is null)
        {
            Status = UserStatus.Inactive;
            PermVersion++;
            RotateSecurityStamp();
        }

        AnonymizedAt ??= at;
        AnonymizationRequest ??= requestNumber;
    }

    public void RotateSecurityStamp() => SecurityStamp = NewStamp();

    private static string NewStamp() => Guid.NewGuid().ToString("N");
}
