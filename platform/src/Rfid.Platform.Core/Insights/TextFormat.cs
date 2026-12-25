using System.Globalization;

namespace Rfid.Platform.Core.Insights;

/// <summary>
/// Formatação pt-BR feita à mão: no leitor a aplicação roda em modo de globalização
/// invariante, em que a cultura "pt-BR" não existe.
/// </summary>
internal static class TextFormat
{
    private static readonly NumberFormatInfo Numbers = new()
    {
        NumberDecimalSeparator = ",",
        NumberGroupSeparator = "."
    };

    public static string Number(double value, int decimals = 0)
    {
        return value.ToString($"N{decimals}", Numbers);
    }

    public static string Percent(double fraction)
    {
        return Number(fraction * 100) + "%";
    }

    public static string Duration(TimeSpan span)
    {
        if (span.TotalSeconds < 90)
        {
            return $"{Number(span.TotalSeconds)} s";
        }

        if (span.TotalMinutes < 90)
        {
            return $"{Number(span.TotalMinutes)} min";
        }

        return span.TotalHours < 48
            ? $"{Number(span.TotalHours)} h"
            : $"{Number(span.TotalDays)} dias";
    }

    public static string Count(int count, string singular, string plural)
    {
        return $"{Number(count)} {(count == 1 ? singular : plural)}";
    }
}
