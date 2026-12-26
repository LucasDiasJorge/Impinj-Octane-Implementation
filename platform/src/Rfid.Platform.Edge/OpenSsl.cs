using System.Runtime.InteropServices;

namespace Rfid.Platform.Edge;

/// <summary>
/// No Linux, HTTPS e a conferência dos pacotes usam o OpenSSL do aparelho. Sem ele o .NET aborta o
/// processo, sem exceção para tratar: é preciso saber antes de usar.
/// </summary>
internal static class OpenSsl
{
    public const string Problem = "este aparelho não tem o OpenSSL (libssl), que o .NET usa para HTTPS e para conferir pacotes";

    /// <summary>As mesmas versões que o .NET procura.</summary>
    private static readonly string[] KnownVersions = ["3", "1.1", "1.0.2", "1.0.0", "10"];

    public static bool IsMissing { get; } = OperatingSystem.IsLinux() && !KnownVersions
        .Append(Environment.GetEnvironmentVariable("CLR_OPENSSL_VERSION_OVERRIDE"))
        .Any(version => version is not null && NativeLibrary.TryLoad($"libssl.so.{version}", out _));
}
