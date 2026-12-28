using FluentValidation;

namespace PFM.Application.Auth;

internal sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(r => r.Name)
            .Cascade(CascadeMode.Stop)
            .Must(name => !string.IsNullOrEmpty(AuthRules.NormalizeName(name)))
            .WithMessage("Nome é obrigatório.")
            .Must(name => AuthRules.NormalizeName(name).Length is >= AuthRules.NameMinLength and <= AuthRules.NameMaxLength)
            .WithMessage($"Nome deve ter entre {AuthRules.NameMinLength} e {AuthRules.NameMaxLength} caracteres.");

        RuleFor(r => AuthRules.NormalizeEmail(r.Email))
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("E-mail é obrigatório.").OverridePropertyName(nameof(RegisterRequest.Email))
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage($"E-mail deve ter no máximo {AuthRules.EmailMaxLength} caracteres.")
            .EmailAddress().WithMessage("E-mail inválido.");

        RuleFor(r => r.Password).Cascade(CascadeMode.Stop).FollowsPasswordPolicy();
    }
}

internal static class PasswordPolicyRules
{
    /// <summary>Política de senha, igual no cadastro, na troca e na recuperação.</summary>
    public static IRuleBuilderOptions<T, string> FollowsPasswordPolicy<T>(this IRuleBuilder<T, string> rule) => rule
        .NotEmpty().WithMessage("Senha é obrigatória.")
        .Length(AuthRules.PasswordMinLength, AuthRules.PasswordMaxLength)
        .WithMessage($"Senha deve ter entre {AuthRules.PasswordMinLength} e {AuthRules.PasswordMaxLength} caracteres.")
        .Must(p => p.Any(char.IsUpper)).WithMessage("Senha deve ter ao menos uma letra maiúscula.")
        .Must(p => p.Any(char.IsLower)).WithMessage("Senha deve ter ao menos uma letra minúscula.")
        .Must(p => p.Any(char.IsDigit)).WithMessage("Senha deve ter ao menos um número.")
        .Must(p => p.Any(c => !char.IsLetterOrDigit(c))).WithMessage("Senha deve ter ao menos um caractere especial.");
}

/// <summary>
/// No login só se exige preenchimento: regras de formato e de senha não são reveladas aqui.
/// </summary>
internal sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("E-mail é obrigatório.")
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage("E-mail inválido.");
        RuleFor(r => r.Password).NotEmpty().WithMessage("Senha é obrigatória.")
            .MaximumLength(AuthRules.PasswordMaxLength).WithMessage("Senha inválida.");
    }
}

internal sealed class ConfirmEmailRequestValidator : AbstractValidator<ConfirmEmailRequest>
{
    public ConfirmEmailRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("E-mail é obrigatório.")
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage("E-mail inválido.");
        RuleFor(r => r.Code).Must(AuthRules.IsValidCode)
            .WithMessage($"Informe o código de {AuthRules.CodeLength} dígitos enviado por e-mail.");
    }
}

internal sealed class ResendConfirmationRequestValidator : AbstractValidator<ResendConfirmationRequest>
{
    public ResendConfirmationRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("E-mail é obrigatório.")
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage("E-mail inválido.");
    }
}

internal sealed class VerifyLoginRequestValidator : AbstractValidator<VerifyLoginRequest>
{
    public VerifyLoginRequestValidator()
    {
        RuleFor(r => r.Code).Must(AuthRules.IsValidCode)
            .WithMessage($"Informe o código de {AuthRules.CodeLength} dígitos enviado por e-mail.");
    }
}

internal sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("E-mail é obrigatório.")
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage("E-mail inválido.");
    }
}

internal sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(r => r.Email).NotEmpty().WithMessage("E-mail é obrigatório.")
            .MaximumLength(AuthRules.EmailMaxLength).WithMessage("E-mail inválido.");
        RuleFor(r => r.Token).NotEmpty().WithMessage("Informe o token enviado por e-mail.")
            .MaximumLength(AuthRules.ResetTokenMaxLength).WithMessage("Token inválido.");
        RuleFor(r => r.NewPassword).Cascade(CascadeMode.Stop).FollowsPasswordPolicy();
    }
}

internal sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(r => r.CurrentPassword).NotEmpty().WithMessage("Senha atual é obrigatória.")
            .MaximumLength(AuthRules.PasswordMaxLength).WithMessage("Senha inválida.");
        RuleFor(r => r.NewPassword).Cascade(CascadeMode.Stop).FollowsPasswordPolicy()
            .NotEqual(r => r.CurrentPassword).WithMessage("A senha nova precisa ser diferente da atual.");
    }
}
