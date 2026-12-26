using Microsoft.Extensions.Logging;

namespace Rfid.Platform.Edge;

/// <summary>Dois programas na mesma pasta misturariam as leituras de dois leitores.</summary>
internal static class DataLock
{
    private const int WindowsSharingViolation = unchecked((int)0x80070020);
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    /// <returns>A trava, ou nulo se o disco nem deixa criar o arquivo: aí é melhor ler do que parar.</returns>
    /// <exception cref="InvalidOperationException">Outro programa segue usando a pasta depois da espera.</exception>
    public static IDisposable? Take(string directory, string name, TimeSpan patience, ILogger logger)
    {
        string path = Path.Combine(directory, name);
        long started = TimeProvider.System.GetTimestamp();

        while (true)
        {
            try
            {
                SafeFile.CreateDirectory(directory);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (IsInUse(exception, path))
            {
                if (TimeProvider.System.GetElapsedTime(started) >= patience)
                {
                    throw new InvalidOperationException(
                        $"Outro rfid-edge já usa a pasta {directory}. Para mais de um leitor na mesma máquina, dê um Edge:DataPath a cada um.",
                        exception);
                }

                Thread.Sleep(Pause);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogError(exception, "Sem acesso a {Path}. O edge segue lendo, mas não guarda nada em disco.", directory);
                return null;
            }
        }
    }

    /// <summary>No Linux a trava não tem um código só dela; o arquivo existir e poder ser lido separa de um disco com defeito.</summary>
    private static bool IsInUse(IOException exception, string path)
    {
        const int LinuxWouldBlock = 11;
        const int MacWouldBlock = 35;

        return File.Exists(path)
            && exception.HResult is WindowsSharingViolation or LinuxWouldBlock or MacWouldBlock;
    }
}
