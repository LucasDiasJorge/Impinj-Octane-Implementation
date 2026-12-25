using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rfid.Platform.Core;

namespace Rfid.Platform.Readers.Edge;

/// <summary>O que vai escrito dentro do pacote.</summary>
public sealed record EdgeManifest(string Version, string Runtime);

/// <summary>
/// Pacote de versão do edge: um zip com o programa publicado e um manifesto. Quem gera é o
/// <c>dotnet publish</c> do projeto Rfid.Platform.Edge.
/// </summary>
public static partial class EdgePackage
{
    public const string ManifestName = "rfid-edge.pacote.json";

    /// <summary>Muito acima do que um pacote ocupa; barra um zip feito para encher o disco.</summary>
    public const long MaxUnpackedBytes = 1L << 30;

    private const int MaxManifestBytes = 4_096;

    /// <summary>Sistema e processador deste processo, no formato dos identificadores do .NET.</summary>
    public static string CurrentRuntime { get; } =
        $"{(OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux")}-"
        + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    public static string ProgramName(string runtime)
    {
        return runtime.StartsWith("win", StringComparison.Ordinal) ? "rfid-edge.exe" : "rfid-edge";
    }

    /// <summary>Confere o pacote sem abrir o conteúdo no disco.</summary>
    /// <exception cref="InvalidDataException">Não é um pacote do edge, com o motivo na mensagem.</exception>
    public static (EdgeManifest Manifest, long UnpackedBytes) Inspect(Stream package)
    {
        using ZipArchive zip = OpenZip(package);

        if (zip.GetEntry(ManifestName) is not { Length: > 0 and <= MaxManifestBytes } entry)
        {
            throw new InvalidDataException($"não é um pacote do rfid-edge: falta o {ManifestName}");
        }

        EdgeManifest manifest;

        try
        {
            using Stream content = entry.Open();
            manifest = JsonSerializer.Deserialize<EdgeManifest>(content, PlatformJson.Options)!;
        }
        catch (JsonException)
        {
            throw new InvalidDataException($"o {ManifestName} está ilegível");
        }

        if (manifest is not { Version: not null, Runtime: not null }
            || !NamePattern().IsMatch(manifest.Version) || !NamePattern().IsMatch(manifest.Runtime))
        {
            throw new InvalidDataException($"o {ManifestName} não diz a versão e o sistema");
        }

        if (zip.GetEntry(ProgramName(manifest.Runtime)) is null)
        {
            throw new InvalidDataException($"falta o programa {ProgramName(manifest.Runtime)}");
        }

        long unpacked = zip.Entries.Sum(item => item.Length);
        return unpacked <= MaxUnpackedBytes
            ? (manifest, unpacked)
            : throw new InvalidDataException("o conteúdo é grande demais para um edge");
    }

    public static async Task<string> HashAsync(Stream content, CancellationToken cancellationToken)
    {
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(content, cancellationToken));
    }

    private static ZipArchive OpenZip(Stream package)
    {
        try
        {
            return new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("não é um arquivo zip", exception);
        }
    }

    /// <summary>Vira nome de arquivo e parte de endereço.</summary>
    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z.-]{0,63}$")]
    private static partial Regex NamePattern();
}
