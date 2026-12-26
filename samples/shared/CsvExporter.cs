using System.Text;

namespace Impinj.Samples;

/// <summary>
/// Exportador de dados de tags para formato CSV.
/// </summary>
public static class CsvExporter
{
    private const string CsvHeader = "EPC,Antena,Primeira Leitura (UTC),Ultima Leitura (UTC),Total Leituras";
    private const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";

    public static void Export(string path, IEnumerable<TagStats> tags)
    {
        StringBuilder csvContent = BuildCsvContent(tags);

        File.WriteAllText(path, csvContent.ToString());

        int tagCount = tags.Count();
        Console.WriteLine($"[CsvExporter] Exportado {tagCount} tags para {path}");
    }

    private static StringBuilder BuildCsvContent(IEnumerable<TagStats> tags)
    {
        StringBuilder builder = new StringBuilder();

        builder.AppendLine(CsvHeader);

        IOrderedEnumerable<TagStats> sortedTags = tags.OrderByDescending(tag => tag.SeenCount);

        foreach (TagStats tag in sortedTags)
        {
            string line = FormatTagLine(tag);
            builder.AppendLine(line);
        }

        return builder;
    }

    private static string FormatTagLine(TagStats tag)
    {
        string firstSeen = tag.FirstSeen.ToString(DateTimeFormat);
        string lastSeen = tag.LastSeen.ToString(DateTimeFormat);

        return $"{tag.Epc},{tag.Antenna},{firstSeen},{lastSeen},{tag.SeenCount}";
    }
}

