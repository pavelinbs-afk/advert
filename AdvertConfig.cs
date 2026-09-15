using System.Text.Json.Serialization;
using CounterStrikeSharp.API.Core;

namespace AdvertPlugin;

public class AdvertConfig : BasePluginConfig
{
    [JsonPropertyName("Commands")]
    public bool Commands { get; set; } = true;

    [JsonPropertyName("RankCommands")]
    public bool RankCommands { get; set; } = true;

    [JsonPropertyName("Socials")]
    public bool Socials { get; set; } = true;

    [JsonPropertyName("ThankYou")]
    public bool ThankYou { get; set; } = true;

    [JsonPropertyName("VipSkins")]
    public bool VipSkins { get; set; } = true;

    [JsonPropertyName("VipRounds")]
    public bool VipRounds { get; set; } = true;

    [JsonPropertyName("Moders")]
    public bool Moders { get; set; } = true;
}
