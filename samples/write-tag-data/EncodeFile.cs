using Impinj.Samples;

namespace WriteTagData;

/// <summary>
/// Arquivo com uma tag por linha: <c>TID,EPC_ATUAL,NOVO_EPC</c>. Linhas vazias ou com <c>#</c> são ignoradas.
/// Qualquer linha errada impede a gravação inteira: é melhor corrigir antes do que gravar pela metade.
/// </summary>
internal static class EncodeFile
{
    private const int HexDigitsPerWord = 4;

    public static Dictionary<string, TagEncodeInfo> Load(string path)
    {
        Dictionary<string, TagEncodeInfo> tags = new();
        string[] lines = File.ReadAllLines(path);

        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();

            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            TagEncodeInfo tag = Parse(line) ?? throw new InvalidDataException(
                $"{path}, linha {index + 1}: esperava TID,EPC_ATUAL,NOVO_EPC em hexadecimal, com o EPC novo do tamanho do atual.");

            if (!tags.TryAdd(tag.Tid, tag))
            {
                throw new InvalidDataException($"{path}, linha {index + 1}: o TID {tag.Tid} está repetido.");
            }
        }

        return tags;
    }

    private static TagEncodeInfo? Parse(string line)
    {
        string[] fields = line.Split(',').Select(EpcText.Normalize).ToArray();

        // Mudar o tamanho exigiria regravar também os PC bits, que dizem quantas palavras o EPC tem.
        return fields.Length == 3 && fields.All(IsHexWords) && fields[1].Length == fields[2].Length
            ? new TagEncodeInfo { Tid = fields[0], CurrentEpc = fields[1], NewEpc = fields[2] }
            : null;
    }

    private static bool IsHexWords(string text)
    {
        return text.Length > 0 && text.Length % HexDigitsPerWord == 0 && text.All(char.IsAsciiHexDigit);
    }
}
