using CounterStrikeSharp.API.Core;

namespace MenuSelector;

/// <summary>
/// Копия API MenuSelector — как в AdminPlugin.
/// Capability: menu_selector. Типы: Chat / HTML / WASD из !menu.
/// </summary>
public enum MenuType
{
    ChatMenu = 1,
    HtmlMenu = 2,
    WasdMenu = 3
}

public interface IMenuSelectorAPI
{
    MenuType GetPlayerMenuType(CCSPlayerController player);
}
