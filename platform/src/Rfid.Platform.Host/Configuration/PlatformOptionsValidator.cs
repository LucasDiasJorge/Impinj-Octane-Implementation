using Microsoft.Extensions.Options;

namespace Rfid.Platform.Host.Configuration;

/// <summary>Recusa configuração inválida na partida, com mensagem que diz o que corrigir.</summary>
internal sealed class PlatformOptionsValidator : IValidateOptions<PlatformOptions>
{
    public ValidateOptionsResult Validate(string? name, PlatformOptions options)
    {
        IReadOnlyList<OptionsError> errors = OptionsCheck.Check(options);

        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors.Select(error => $"{error.Field}: {error.Message}"));
    }
}
