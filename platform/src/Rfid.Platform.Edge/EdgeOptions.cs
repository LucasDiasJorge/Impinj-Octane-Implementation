using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>
/// Seção "Edge": só o que é preciso para achar a central. Antenas, potência, filtro e o resto
/// são configurados lá.
/// </summary>
public sealed class EdgeOptions
{
    public const string SectionName = "Edge";

    /// <summary>Endereço da central, como <c>https://rfid.suaempresa.com</c>.</summary>
    public string CentralUrl { get; set; } = string.Empty;

    /// <summary>Chave deste leitor, gerada na central. É ela que diz qual leitor é este.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Onde guardar a última configuração e as leituras que esperam a rede.</summary>
    public string DataPath { get; set; } = "data";

    public string ResolveDataPath(IHostEnvironment environment)
    {
        return Path.GetFullPath(DataPath, environment.ContentRootPath);
    }
}

internal sealed class EdgeOptionsValidator : IValidateOptions<EdgeOptions>
{
    public ValidateOptionsResult Validate(string? name, EdgeOptions options)
    {
        List<string> errors = [];

        if (!Uri.TryCreate(options.CentralUrl, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("Edge:CentralUrl: informe o endereço completo da central, com http ou https.");
        }

        if (!options.Key.StartsWith(EdgeProtocol.KeyPrefix, StringComparison.Ordinal))
        {
            errors.Add("Edge:Key: informe a chave gerada na central, em Configurações, Leitores. Ela começa com "
                + $"{EdgeProtocol.KeyPrefix}");
        }

        if (string.IsNullOrWhiteSpace(options.DataPath))
        {
            errors.Add("Edge:DataPath: é obrigatório.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
