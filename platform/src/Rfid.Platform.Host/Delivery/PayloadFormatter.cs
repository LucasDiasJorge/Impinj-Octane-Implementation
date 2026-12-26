using System.Security.Cryptography;
using System.Text;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Host.Delivery;

/// <summary>Monta e assina o corpo enviado à API externa.</summary>
public static class PayloadFormatter
{
    public static string Format(DeliveryFormat format, string site, string deliveryId, IReadOnlyList<PlatformEvent> events)
    {
        return format == DeliveryFormat.Legacy ? FormatLegacy(events) : FormatEvents(site, deliveryId, events);
    }

    /// <summary>
    /// Assinatura no formato "t={unix},v1={hex}". O instante entra no conteúdo assinado,
    /// então o destino pode recusar entregas antigas repetidas por terceiros.
    /// </summary>
    public static string Sign(string secret, long unixSeconds, string body)
    {
        byte[] hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{unixSeconds}.{body}"));
        return $"t={unixSeconds},v1={Convert.ToHexStringLower(hash)}";
    }

    private static string FormatEvents(string site, string deliveryId, IReadOnlyList<PlatformEvent> events)
    {
        return PlatformJson.Serialize(new { deliveryId, site, events });
    }

    /// <summary>Reproduz o corpo do projeto structured, inclusive o EPC agrupado de 4 em 4.</summary>
    private static string FormatLegacy(IReadOnlyList<PlatformEvent> events)
    {
        return PlatformJson.Serialize(new
        {
            data = events.Select(platformEvent => new
            {
                epc = HexText.ToWordString(platformEvent.Tag!.Epc),
                antenna = platformEvent.Antenna,
                timestamp = platformEvent.OccurredAt.ToUnixTimeSeconds()
            })
        });
    }
}
