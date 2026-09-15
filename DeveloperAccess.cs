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

    public static string GetAdminsFilePath()
    {
        return Path.Combine(
            Server.GameDirectory,
            "csgo",
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "AdminPlugin",
            "admins.json");
    }

    public static bool IsDeveloper(CCSPlayerController? player)
    {
        if (player is not { IsValid: true } || player.IsBot || player.IsHLTV)
            return false;

        var steam64 = player.AuthorizedSteamID?.SteamId64 ?? player.SteamID;
        if (steam64 == 0)
            return false;

        return HasDeveloperImmunity(steam64);
    }

    public static bool HasDeveloperImmunity(ulong steamId64)
    {
        var path = GetAdminsFilePath();
        if (!File.Exists(path))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object)
                    continue;

                if (!TryGetImmunity(entry.Value, out var immunity) || immunity < RequiredImmunity)
                    continue;

                if (!entry.Value.TryGetProperty("identity", out var identityEl))
                    continue;

                var identity = identityEl.GetString();
                if (string.IsNullOrWhiteSpace(identity))
                    continue;

                if (MatchesSteamId(identity, steamId64))
                    return true;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] Ошибка чтения AdminPlugin/admins.json: {ex.Message}");
        }

        return false;
    }

    private static bool TryGetImmunity(JsonElement entry, out uint immunity)
    {
        immunity = 0;
        if (!entry.TryGetProperty("immunity", out var immunityEl))
            return false;

        if (immunityEl.ValueKind == JsonValueKind.Number && immunityEl.TryGetUInt32(out immunity))
            return true;

        if (immunityEl.ValueKind == JsonValueKind.String &&
            uint.TryParse(immunityEl.GetString(), out immunity))
            return true;

        return false;
    }

    private static bool MatchesSteamId(string identity, ulong steamId64)
    {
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
