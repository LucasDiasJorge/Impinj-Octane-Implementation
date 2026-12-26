using System.Globalization;
using System.Text.RegularExpressions;

namespace Impinj.Samples;

/// <summary>Linha de comando de um sample: <c>192.168.1.50 --antenas 1,3 --potencia 20</c>.</summary>
public sealed partial class SampleArgs
{
    private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _hostname = string.Empty;

    public SampleArgs(string[] args, string usage)
    {
        HashSet<string> known = OptionPattern().Matches(usage).Select(match => match.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];

            if (known.Contains(arg))
            {
                _options[arg] = index + 1 < args.Length ? args[++index] : throw new SampleUsageException($"Faltou o valor de {arg}.");
            }
            else if (_hostname.Length == 0 && !arg.StartsWith('-'))
            {
                _hostname = arg;
            }
            else
            {
                throw new SampleUsageException($"Não entendi \"{arg}\".");
            }
        }

        if (_hostname.Length == 0)
        {
            throw new SampleUsageException("Diga o IP ou o nome do leitor.");
        }
    }

    /// <summary>O leitor pedido, com estes valores para o que não veio na linha de comando.</summary>
    public ReaderConfig Reader(double transmitPower = 20, ushort session = 1)
    {
        return new ReaderConfig
        {
            Hostname = _hostname,
            TransmitPower = Number("--potencia", transmitPower),
            EnabledAntennas = List("--antenas", "1").Select(port => ushort.TryParse(port, out ushort number) && number > 0
                ? number
                : throw new SampleUsageException($"\"{port}\" não é um número de antena.")).ToArray(),
            Session = session
        };
    }

    public string Text(string option, string fallback)
    {
        return _options.GetValueOrDefault(option, fallback);
    }

    public string Required(string option)
    {
        return _options.GetValueOrDefault(option) ?? throw new SampleUsageException($"Faltou {option}.");
    }

    public string[] List(string option, string fallback)
    {
        return Text(option, fallback).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public double Number(string option, double fallback)
    {
        // Aceita 22.5 e 22,5, qualquer que seja o idioma da máquina.
        return !_options.TryGetValue(option, out string? text) ? fallback
            : double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number
            : throw new SampleUsageException($"{option} precisa ser um número, e veio \"{text}\".");
    }

    [GeneratedRegex("--[a-z]+")]
    private static partial Regex OptionPattern();
}

public sealed class SampleUsageException(string message) : Exception(message);
