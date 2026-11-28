using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json;

namespace Rebalancer.LeaseCoordination.Clients;

/// <summary>
///     PRB-0013: the text form of a client record's assigned resources in the SQL Server and PostgreSQL stores. 6.x
///     joined the names with commas and split them on commas, so a name with a comma arrived as several resources. A list
///     whose names contain no comma is written exactly as 6.x writes it, so 6.x nodes in the same group read it unchanged;
///     any other list is written as a JSON array of strings. Reading accepts both.
/// </summary>
internal static class ResourceListText
{
    public static string Encode(IEnumerable<string> resources)
    {
        var list = resources.ToList();
        var joined = string.Join(",", list);
        // the comma form is exact unless a name has a comma, or the joined text would itself read as a JSON array
        return list.Any(x => x.Contains(',')) || TryReadJson(joined, out _) ? JsonSerializer.Serialize(list) : joined;
    }

    public static List<string> Decode(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new List<string>();
        }

        return TryReadJson(text, out var resources) ? resources : text.Split(
                new[]
                {
                    ',',
                },
                StringSplitOptions.RemoveEmptyEntries
            )
            .ToList();
    }

    private static bool TryReadJson(string text, [NotNullWhen(true)] out List<string>? resources)
    {
        resources = null;
        if (!text.StartsWith('['))
        {
            return false;
        }

        try
        {
            // JSON may hold null elements, which the comma form cannot have: then this is not a list written by Encode
            var read = JsonSerializer.Deserialize<List<string?>>(text);
            if (read == null || read.Any(x => x == null))
            {
                return false;
            }

            resources = read.Select(x => x!).ToList();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
