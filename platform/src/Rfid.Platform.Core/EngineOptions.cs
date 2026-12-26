using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Presence;

namespace Rfid.Platform.Core;

public class EngineOptions
{
    public FilterOptions Filter { get; set; } = new();
    public PresenceOptions Presence { get; set; } = new();
    public InsightOptions Insights { get; set; } = new();
    public Dictionary<string, ZoneOptions> Zones { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<FlowOptions> Flows { get; set; } = [];
}
