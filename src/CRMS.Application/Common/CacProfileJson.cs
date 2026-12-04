using System.Text.Json;
using CRMS.Domain.Interfaces;

namespace CRMS.Application.Common;

/// <summary>
/// Reads the CAC answer a case stored (NAMP, RH-SHF and corporate cases keep
/// <c>JsonSerializer.Serialize(SmartComplyCacResult)</c> in their CacRawJson column) back into the
/// record, so the company card and the loan packs can show everything the registry sent rather than
/// the handful of columns copied beside it. Answers stored before the record gained a member read
/// with that member at its default. Never throws: blank or unreadable JSON reads as null.
/// </summary>
public static class CacProfileJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public static SmartComplyCacResult? Read(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return null;
        try
        {
            return JsonSerializer.Deserialize<SmartComplyCacResult>(rawJson, Options);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The list to show as "people at the registry": every affiliate when the answer carries
    /// them, else the directors and shareholders alone (older stored answers).</summary>
    public static IReadOnlyList<SmartComplyCacDirector> People(SmartComplyCacResult? profile) =>
        profile is null ? [] : (profile.Affiliates is { Count: > 0 } all ? all : profile.Directors ?? []);
}
