using Recs.Domain.ValueObjects;

namespace Recs.Seeder.Iom;

/// <summary>
/// Isle of Man geographic bounds check plus fallback coordinate lookup for
/// major Manx sports grounds, cultural venues, and towns/villages.
/// </summary>
public static class IomGeoLookup
{
    public const double MinLatitude = 54.03;
    public const double MaxLatitude = 54.44;
    public const double MinLongitude = -4.86;
    public const double MaxLongitude = -4.29;

    private static readonly Dictionary<string, GeoLocation> KnownPlaces = new(StringComparer.OrdinalIgnoreCase)
    {
        // Key sports grounds & event venues
        ["The Bowl"] = new(54.1476, -4.4995),
        ["National Sports Centre"] = new(54.1473, -4.4999),
        ["NSC"] = new(54.1473, -4.4999),
        ["Nobles Park"] = new(54.1656, -4.4810),
        ["Noble's Park"] = new(54.1656, -4.4810),
        ["TT Grandstand"] = new(54.1678, -4.4777),
        ["Villa Marina"] = new(54.1566, -4.4775),
        ["Gaiety Theatre"] = new(54.1544, -4.4792),
        ["VillaGaiety"] = new(54.1566, -4.4775),
        ["Broadway Cinema"] = new(54.1566, -4.4775),
        ["Dragons Castle"] = new(54.1566, -4.4775),
        ["Dragon's Castle"] = new(54.1566, -4.4775),
        ["Manx Museum"] = new(54.1547, -4.4847),
        ["House of Manannan"] = new(54.2229, -4.6967),
        ["Peel Castle"] = new(54.2264, -4.6987),
        ["Castle Rushen"] = new(54.0737, -4.6528),
        ["Laxey Wheel"] = new(54.2367, -4.4044),
        ["Cregneash"] = new(54.0725, -4.7731),
        ["Milntown"] = new(54.3204, -4.4071),
        ["Curraghs Wildlife Park"] = new(54.3247, -4.5131),
        ["Port-e-Chee"] = new(54.1614, -4.5048),
        ["Ballafletcher"] = new(54.1642, -4.5135),
        ["Tromode"] = new(54.1665, -4.4968),
        ["Cronkbourne"] = new(54.1657, -4.4961),
        ["Mooragh Park"] = new(54.3272, -4.3826),
        ["Peel AFC"] = new(54.2202, -4.6887),
        ["Peel Centenary Centre"] = new(54.2225, -4.6929),
        ["Erin Arts Centre"] = new(54.0846, -4.7564),
        ["Kensington Arts"] = new(54.1541, -4.4857),
        ["Billown Circuit"] = new(54.0848, -4.6562),
        ["Jurby Airfield"] = new(54.3614, -4.5186),
        ["King William's College"] = new(54.0793, -4.6331),
        ["Castletown Stadium"] = new(54.0757, -4.6524),

        // Isle of Man towns & villages
        ["Douglas"] = new(54.1523, -4.4861),
        ["Onchan"] = new(54.1731, -4.4517),
        ["Peel"] = new(54.2219, -4.6910),
        ["Ramsey"] = new(54.3227, -4.3853),
        ["Castletown"] = new(54.0744, -4.6536),
        ["Port Erin"] = new(54.0849, -4.7574),
        ["Port St Mary"] = new(54.0746, -4.7393),
        ["Laxey"] = new(54.2300, -4.4008),
        ["Kirk Michael"] = new(54.2869, -4.5858),
        ["Ballasalla"] = new(54.0981, -4.6305),
        ["St John's"] = new(54.2028, -4.6422),
        ["St Johns"] = new(54.2028, -4.6422),
        ["Crosby"] = new(54.1839, -4.5675),
        ["Union Mills"] = new(54.1681, -4.5271),
        ["Foxdale"] = new(54.1656, -4.6350),
        ["Sulby"] = new(54.3164, -4.4856),
        ["Jurby"] = new(54.3556, -4.5444),
        ["Andreas"] = new(54.3653, -4.4394),
        ["Bride"] = new(54.3831, -4.3867),
        ["Colby"] = new(54.0947, -4.7081),
        ["Santon"] = new(54.1172, -4.5819)
    };

    private static readonly Dictionary<string, GeoLocation> Towns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Douglas"] = new(54.1523, -4.4861),
        ["Onchan"] = new(54.1731, -4.4517),
        ["Peel"] = new(54.2219, -4.6910),
        ["Ramsey"] = new(54.3227, -4.3853),
        ["Castletown"] = new(54.0744, -4.6536),
        ["Port Erin"] = new(54.0849, -4.7574),
        ["Port St Mary"] = new(54.0746, -4.7393),
        ["Laxey"] = new(54.2300, -4.4008),
        ["Kirk Michael"] = new(54.2869, -4.5858),
        ["Ballasalla"] = new(54.0981, -4.6305),
        ["St John's"] = new(54.2028, -4.6422),
        ["Crosby"] = new(54.1839, -4.5675),
        ["Union Mills"] = new(54.1681, -4.5271),
        ["Foxdale"] = new(54.1656, -4.6350),
        ["Sulby"] = new(54.3164, -4.4856),
        ["Jurby"] = new(54.3556, -4.5444),
        ["Andreas"] = new(54.3653, -4.4394),
        ["Bride"] = new(54.3831, -4.3867),
        ["Colby"] = new(54.0947, -4.7081),
        ["Santon"] = new(54.1172, -4.5819)
    };

    public static bool IsWithinIsleOfMan(double latitude, double longitude) =>
        latitude is >= MinLatitude and <= MaxLatitude &&
        longitude is >= MinLongitude and <= MaxLongitude;

    public static string FindNearestTown(double latitude, double longitude)
    {
        var point = new GeoLocation(latitude, longitude);
        string nearest = "Douglas";
        double bestDist = double.MaxValue;

        foreach (var (town, coord) in Towns)
        {
            var dist = point.DistanceToKm(coord);
            if (dist < bestDist)
            {
                bestDist = dist;
                nearest = town;
            }
        }

        return nearest;
    }

    public static bool TryResolve(string? venue, string? town, out GeoLocation location)
    {
        if (!string.IsNullOrWhiteSpace(venue))
        {
            var trimmedVenue = venue.Trim();
            if (KnownPlaces.TryGetValue(trimmedVenue, out location))
                return true;

            foreach (var kvp in KnownPlaces)
            {
                if (trimmedVenue.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase))
                {
                    location = kvp.Value;
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(town) &&
            KnownPlaces.TryGetValue(town.Trim(), out location))
        {
            return true;
        }

        location = default;
        return false;
    }
}
