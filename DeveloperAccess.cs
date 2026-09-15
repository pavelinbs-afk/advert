using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities;

namespace AdvertPlugin;

/// <summary>
/// Доступ только для разработчиков из AdminPlugin/admins.json с immunity >= 100.
/// </summary>
internal static class DeveloperAccess
{
    public const int RequiredImmunity = 100;

    public static IEnumerable<string> GetAdminsFileCandidates()
    {
        // Server.GameDirectory обычно уже .../csgo
        yield return Path.Combine(
            Server.GameDirectory,
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "AdminPlugin",
            "admins.json");

        // На некоторых установках GameDirectory — родитель csgo
        yield return Path.Combine(
            Server.GameDirectory,
            "csgo",
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "AdminPlugin",
            "admins.json");
    }

    public static string? FindAdminsFilePath()
    {
        foreach (var path in GetAdminsFileCandidates())
        {
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public static bool IsDeveloper(CCSPlayerController? player, out string reason)
    {
        reason = string.Empty;

        if (player is not { IsValid: true } || player.IsBot || player.IsHLTV)
        {
            reason = "invalid player";
            return false;
        }

        var steam64 = player.AuthorizedSteamID?.SteamId64 ?? 0;
        if (steam64 == 0)
            steam64 = player.SteamID;

        if (steam64 == 0)
        {
            reason = "steam id not ready";
            return false;
        }

        var path = FindAdminsFilePath();
        if (path == null)
        {
            reason = "admins.json not found. Tried: " + string.Join(" | ", GetAdminsFileCandidates());
            return false;
        }

        if (!TryGetImmunityFromFile(path, steam64, out var immunity))
        {
            reason = $"steam {steam64} not found in {path}";
            return false;
        }

        if (immunity < RequiredImmunity)
        {
            reason = $"steam {steam64} immunity={immunity}, need>={RequiredImmunity}";
            return false;
        }

        return true;
    }

    public static bool IsDeveloper(CCSPlayerController? player)
        => IsDeveloper(player, out _);

    private static bool TryGetImmunityFromFile(string path, ulong steamId64, out uint immunity)
    {
        immunity = 0;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in root.EnumerateObject())
                {
                    if (TryMatchEntry(entry.Name, entry.Value, steamId64, out immunity))
                        return true;
                }
            }
            else if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in root.EnumerateArray())
                {
                    if (TryMatchEntry(null, entry, steamId64, out immunity))
                        return true;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] Ошибка чтения {path}: {ex.Message}");
        }

        return false;
    }

    private static bool TryMatchEntry(string? key, JsonElement entry, ulong steamId64, out uint immunity)
    {
        immunity = 0;

        if (entry.ValueKind != JsonValueKind.Object)
        {
            // Ключ объекта сам может быть SteamID
            if (!string.IsNullOrWhiteSpace(key) && MatchesSteamId(key, steamId64))
            {
                immunity = RequiredImmunity;
                return true;
            }

            return false;
        }

        if (!TryGetImmunity(entry, out immunity))
            immunity = 0;

        if (MatchesSteamId(key, steamId64))
            return true;

        foreach (var propName in new[] { "identity", "Identity", "steamid", "SteamId", "steam_id", "steamid64", "SteamID" })
        {
            if (!TryGetPropertyIgnoreCase(entry, propName, out var identityEl))
                continue;

            var identity = identityEl.ValueKind == JsonValueKind.Number
                ? identityEl.GetRawText()
                : identityEl.GetString();

            if (!string.IsNullOrWhiteSpace(identity) && MatchesSteamId(identity, steamId64))
                return true;
        }

        return false;
    }

    private static bool TryGetImmunity(JsonElement entry, out uint immunity)
    {
        immunity = 0;

        foreach (var propName in new[] { "immunity", "Immunity" })
        {
            if (!TryGetPropertyIgnoreCase(entry, propName, out var immunityEl))
                continue;

            if (immunityEl.ValueKind == JsonValueKind.Number && immunityEl.TryGetUInt32(out immunity))
                return true;

            if (immunityEl.ValueKind == JsonValueKind.String &&
                uint.TryParse(immunityEl.GetString(), out immunity))
                return true;
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool MatchesSteamId(string? identity, ulong steamId64)
    {
        if (string.IsNullOrWhiteSpace(identity))
            return false;

        identity = identity.Trim();

        if (ulong.TryParse(identity, out var parsed) && parsed == steamId64)
            return true;

        try
        {
            return new SteamID(identity).SteamId64 == steamId64;
        }
        catch
        {
            return false;
        }
    }
}
