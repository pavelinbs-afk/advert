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

    /// <summary>Показывать в ротации уведомление о скидках с сайта (когда скидка активна).</summary>
    [JsonPropertyName("Discounts")]
    public bool Discounts { get; set; } = true;

    /// <summary>Реклама бонуса x1.5 за Perfecteam / Perfect Team в нике.</summary>
    [JsonPropertyName("BrandNick")]
    public bool BrandNick { get; set; } = true;

    [JsonPropertyName("SaleApiUrl")]
    public string SaleApiUrl { get; set; } = "https://perfecteam.ru/api/shop/sale";

    [JsonPropertyName("SaleShopUrl")]
    public string SaleShopUrl { get; set; } = "https://perfecteam.ru/shop";

    [JsonPropertyName("SaleBrand")]
    public string SaleBrand { get; set; } = "perfecteam.ru";

    /// <summary>Как часто опрашивать API скидок (сек).</summary>
    [JsonPropertyName("SalePollSeconds")]
    public float SalePollSeconds { get; set; } = 60f;
}
