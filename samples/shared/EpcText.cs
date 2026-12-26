namespace Impinj.Samples;

/// <summary>
/// O <c>ToString()</c> do SDK separa o EPC em blocos ("E280 1160 ..."). Comparar com ele falha assim que o
/// texto passa de quatro dígitos, então aqui tudo é comparado sem espaços: com <c>ToHexString()</c> e isto.
/// </summary>
public static class EpcText
{
    public static string Normalize(string epc)
    {
        return epc.Replace(" ", string.Empty).ToUpperInvariant();
    }
}
