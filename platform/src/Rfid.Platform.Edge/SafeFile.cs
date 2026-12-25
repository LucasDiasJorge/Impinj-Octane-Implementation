using System.Text;

namespace Rfid.Platform.Edge;

/// <summary>Gravação que uma queda de energia não deixa pela metade.</summary>
internal static class SafeFile
{
    public static void Write(string path, string text)
    {
        Write(path, stream => stream.Write(Encoding.UTF8.GetBytes(text)));
    }

    public static void Write(string path, Action<Stream> write)
    {
        string temporary = $"{path}.tmp";

        try
        {
            using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write))
            {
                write(file);
                file.Flush(flushToDisk: true);
            }

            // Só depois de completo ele ganha o nome definitivo.
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Sobra um arquivo sem uso.
        }
    }

    /// <summary>Só o dono entra: a pasta guarda leituras e a configuração.</summary>
    public static void CreateDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
