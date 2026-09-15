using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Menu;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using MenuSelector;

namespace AdvertPlugin;

/// <summary>
/// Меню Advert: тип из MenuSelector (!menu), пагинация и anti-flicker — как AdminPlugin.
/// </summary>
internal sealed class AdvertMenuUi
{
    private const string CapabilityName = "menu_selector";

    /// <summary>Как AdminPlugin: пунктов на странице (слоты !1–!4), !7 назад, !8 вперёд, !9 закрыть.</summary>
    private const int PerPage = 4;

    /// <summary>CS2 PrintToCenterHtml(duration) ≈ мс. Длинный chunk + частый refresh = без мигания.</summary>
    private const int CenterHudChunkMs = 20000;
    private const int CenterHudCloseMs = 5000;
    private const float CenterHudRefreshSeconds = 0.02f;
    private const float CenterHudMaxLiveSeconds = 300f;
    private const float WasdPollSeconds = 0.05f;

    private readonly BasePlugin _plugin;
    private readonly PluginCapability<IMenuSelectorAPI> _capability = new(CapabilityName);

    private IMenuSelectorAPI? _api;
    private bool _resolveLogged;

    private readonly Dictionary<string, WasdSession> _wasdBySteam = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AdvertOpenMenu> _openBySteam = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SustainedHud> _htmlSustainBySteam = new(StringComparer.Ordinal);
    private CounterStrikeSharp.API.Modules.Timers.Timer? _wasdPollTimer;

    private sealed class AdvertMenuOption
    {
        public string Label = "";
        public Action<CCSPlayerController> OnSelect = _ => { };
    }

    private sealed class AdvertOpenMenu
    {
        public string Title = "Advert";
        public List<AdvertMenuOption> AllItems = new();
        public int Page;
        public bool FromMainMenu;
        public string Html = "";
    }

    private sealed class WasdSession
    {
        public string Title = "Advert";
        public List<AdvertMenuOption> PageOptions = new();
        public List<(char Digit, Action<CCSPlayerController> Action)> DigitActions = new();
        public int SelectedIndex;
        public PlayerButtons PrevButtons;
        public long LastActionMs;
        public float SavedVelocityModifier = 1f;
        public bool MovementLocked;
    }

    private sealed class SustainedHud
    {
        public CounterStrikeSharp.API.Modules.Timers.Timer Repeat = null!;
        public CounterStrikeSharp.API.Modules.Timers.Timer? Expire;
    }

    public AdvertMenuUi(BasePlugin plugin)
    {
        _plugin = plugin;
    }

    public void Init()
    {
        TryResolve();
        _plugin.AddTimer(2f, TryResolve);
        _plugin.AddTimer(5f, TryResolve);

        _wasdPollTimer?.Kill();
        _wasdPollTimer = _plugin.AddTimer(WasdPollSeconds, PollWasd, TimerFlags.REPEAT);
    }

    public void Shutdown()
    {
        _wasdPollTimer?.Kill();
        _wasdPollTimer = null;

        foreach (var key in _wasdBySteam.Keys.ToList())
            ClearWasd(key);

        foreach (var key in _htmlSustainBySteam.Keys.ToList())
            StopHtmlSustain(key);

        _openBySteam.Clear();
    }

    public MenuType GetPreferredType(CCSPlayerController player)
    {
        if (_api == null)
            TryResolve();

        if (_api == null)
            return MenuType.HtmlMenu;

        try
        {
            return _api.GetPlayerMenuType(player);
        }
        catch
        {
            return MenuType.HtmlMenu;
        }
    }

    public void Open(
        CCSPlayerController player,
        string title,
        IReadOnlyList<(string Label, Action<CCSPlayerController> OnSelect)> items,
        bool fromMainMenu,
        int? keepPage = null)
    {
        string steam = GetSteamKey(player);
        if (string.IsNullOrEmpty(steam))
            return;

        ClearWasd(steam);
        try { MenuManager.CloseActiveMenu(player); } catch { /* ignore */ }

        var all = items.Select(i => new AdvertMenuOption { Label = i.Label, OnSelect = i.OnSelect }).ToList();
        int totalPages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)PerPage));
        int page = Math.Clamp(keepPage ?? 0, 0, totalPages - 1);

        var open = new AdvertOpenMenu
        {
            Title = title,
            AllItems = all,
            Page = page,
            FromMainMenu = fromMainMenu,
            Html = BuildPageHtml(title, all, page, fromMainMenu)
        };
        _openBySteam[steam] = open;

        MenuType preferred = GetPreferredType(player);

        switch (preferred)
        {
            case MenuType.ChatMenu:
                StopHtmlSustain(steam);
                OpenChat(player, open);
                break;
            case MenuType.WasdMenu:
                StopHtmlSustain(steam);
                OpenWasd(player, steam, open);
                break;
            default:
                OpenHtml(player, steam, open);
                break;
        }
    }

    public bool TryHandleChatDigit(CCSPlayerController player, string text)
    {
        string steam = GetSteamKey(player);
        if (string.IsNullOrEmpty(steam) || !_openBySteam.TryGetValue(steam, out var open) || open == null)
            return false;

        string trimmed = text.Trim();
        bool wasd = _wasdBySteam.ContainsKey(steam);

        if (string.Equals(trimmed, "!", StringComparison.Ordinal))
            return wasd;

        if (Regex.IsMatch(trimmed, @"^![1-9]$", RegexOptions.IgnoreCase))
        {
            char digit = char.ToUpperInvariant(trimmed[1]);
            return HandleDigit(player, steam, open, digit);
        }

        // bind / say без «!» — одна цифра
        if (!wasd && trimmed.Length == 1 && trimmed[0] >= '1' && trimmed[0] <= '9')
            return HandleDigit(player, steam, open, trimmed[0]);

        return false;
    }

    public void Close(CCSPlayerController player)
    {
        string steam = GetSteamKey(player);
        if (string.IsNullOrEmpty(steam))
            return;

        ClearWasd(steam);
        StopHtmlSustain(steam);
        _openBySteam.Remove(steam);
        try { MenuManager.CloseActiveMenu(player); } catch { /* ignore */ }
        // Короткий clear HUD
        try { player.PrintToCenterHtml(" ", CenterHudCloseMs); } catch { /* ignore */ }
    }

    private bool HandleDigit(CCSPlayerController player, string steam, AdvertOpenMenu open, char digit)
    {
        int totalPages = Math.Max(1, (int)Math.Ceiling(open.AllItems.Count / (double)PerPage));

        if (digit == '7')
        {
            if (open.Page > 0)
            {
                open.Page--;
                ReopenSame(player, open);
            }
            else if (open.FromMainMenu)
            {
                Close(player);
                player.ExecuteClientCommandFromServer("css_menu");
            }

            return true;
        }

        if (digit == '8')
        {
            if (open.Page + 1 < totalPages)
            {
                open.Page++;
                ReopenSame(player, open);
            }

            return true;
        }

        if (digit == '9')
        {
            Close(player);
            return true;
        }

        if (digit < '1' || digit > '0' + PerPage)
            return false;

        int slot = digit - '1';
        int index = open.Page * PerPage + slot;
        if (index < 0 || index >= open.AllItems.Count)
            return false;

        open.AllItems[index].OnSelect(player);
        return true;
    }

    private void ReopenSame(CCSPlayerController player, AdvertOpenMenu open)
    {
        var items = open.AllItems.Select(o => (o.Label, o.OnSelect)).ToList();
        Open(player, open.Title, items, open.FromMainMenu, keepPage: open.Page);
    }

    private void OpenChat(CCSPlayerController player, AdvertOpenMenu open)
    {
        int totalPages = Math.Max(1, (int)Math.Ceiling(open.AllItems.Count / (double)PerPage));
        var chat = new ChatMenu($"{open.Title} ({open.Page + 1}/{totalPages})");

        int start = open.Page * PerPage;
        for (int i = 0; i < PerPage && start + i < open.AllItems.Count; i++)
        {
            int idx = start + i;
            char digit = (char)('1' + i);
            var item = open.AllItems[idx];
            chat.AddMenuOption($"{digit}. {item.Label}", (p, _) =>
            {
                if (p is { IsValid: true })
                    item.OnSelect(p);
            });
        }

        bool showBack = open.Page > 0 || open.FromMainMenu;
        if (showBack)
        {
            chat.AddMenuOption("7. Назад", (p, _) =>
            {
                if (p is { IsValid: true } && _openBySteam.TryGetValue(GetSteamKey(p), out var o) && o != null)
                    HandleDigit(p, GetSteamKey(p), o, '7');
            });
        }

        if (open.Page + 1 < totalPages)
        {
            chat.AddMenuOption("8. Вперёд", (p, _) =>
            {
                if (p is { IsValid: true } && _openBySteam.TryGetValue(GetSteamKey(p), out var o) && o != null)
                    HandleDigit(p, GetSteamKey(p), o, '8');
            });
        }

        chat.AddMenuOption("9. Закрыть", (p, _) =>
        {
            if (p is { IsValid: true })
                Close(p);
        });

        MenuManager.OpenChatMenu(player, chat);
    }

    private void OpenHtml(CCSPlayerController player, string steam, AdvertOpenMenu open)
    {
        open.Html = BuildPageHtml(open.Title, open.AllItems, open.Page, open.FromMainMenu);
        StartHtmlSustain(player, steam, open.Html);
    }

    private void StartHtmlSustain(CCSPlayerController player, string steam, string html)
    {
        StopHtmlSustain(steam);

        // Сразу + частый refresh с длинным duration — как AdminPlugin (без мигания).
        player.PrintToCenterHtml(html, CenterHudChunkMs);

        CounterStrikeSharp.API.Modules.Timers.Timer? repeat = null;
        repeat = _plugin.AddTimer(CenterHudRefreshSeconds, () =>
        {
            try
            {
                if (!_openBySteam.TryGetValue(steam, out var open) || open == null)
                {
                    StopHtmlSustain(steam);
                    return;
                }

                var pl = FindBySteam(steam);
                if (pl == null || !pl.IsValid || pl.IsBot)
                {
                    StopHtmlSustain(steam);
                    _openBySteam.Remove(steam);
                    return;
                }

                pl.PrintToCenterHtml(open.Html, CenterHudChunkMs);
            }
            catch
            {
                // ignore
            }
        }, TimerFlags.REPEAT);

        var expire = _plugin.AddTimer(CenterHudMaxLiveSeconds, () =>
        {
            StopHtmlSustain(steam);
            _openBySteam.Remove(steam);
        });

        _htmlSustainBySteam[steam] = new SustainedHud { Repeat = repeat!, Expire = expire };
    }

    private void OpenWasd(CCSPlayerController player, string steam, AdvertOpenMenu open)
    {
        BuildPageActions(open, out var pageOptions, out var digitActions);

        float saved = CaptureVelocity(player);
        var session = new WasdSession
        {
            Title = open.Title,
            PageOptions = pageOptions,
            DigitActions = digitActions,
            SelectedIndex = 0,
            PrevButtons = player.Buttons,
            LastActionMs = Environment.TickCount64,
            SavedVelocityModifier = saved,
            MovementLocked = true
        };
        _wasdBySteam[steam] = session;
        ApplyMovementLock(player);
        // WASD-HUD тоже через sustain, иначе мигает
        open.Html = BuildWasdHtml(session);
        StartHtmlSustain(player, steam, open.Html);
    }

    private void BuildPageActions(
        AdvertOpenMenu open,
        out List<AdvertMenuOption> pageOptions,
        out List<(char Digit, Action<CCSPlayerController> Action)> digitActions)
    {
        pageOptions = new List<AdvertMenuOption>();
        digitActions = new List<(char, Action<CCSPlayerController>)>();

        int totalPages = Math.Max(1, (int)Math.Ceiling(open.AllItems.Count / (double)PerPage));
        int start = open.Page * PerPage;

        for (int i = 0; i < PerPage && start + i < open.AllItems.Count; i++)
        {
            var item = open.AllItems[start + i];
            char digit = (char)('1' + i);
            pageOptions.Add(item);
            digitActions.Add((digit, item.OnSelect));
        }

        bool showBack = open.Page > 0 || open.FromMainMenu;
        if (showBack)
        {
            pageOptions.Add(new AdvertMenuOption { Label = open.Page > 0 ? "Назад" : "В !menu" });
            digitActions.Add(('7', p =>
            {
                if (_openBySteam.TryGetValue(GetSteamKey(p), out var o) && o != null)
                    HandleDigit(p, GetSteamKey(p), o, '7');
            }));
        }

        if (open.Page + 1 < totalPages)
        {
            pageOptions.Add(new AdvertMenuOption { Label = "Вперёд" });
            digitActions.Add(('8', p =>
            {
                if (_openBySteam.TryGetValue(GetSteamKey(p), out var o) && o != null)
                    HandleDigit(p, GetSteamKey(p), o, '8');
            }));
        }

        pageOptions.Add(new AdvertMenuOption { Label = "Закрыть" });
        digitActions.Add(('9', Close));
    }

    private static string BuildPageHtml(
        string title,
        List<AdvertMenuOption> all,
        int page,
        bool fromMainMenu)
    {
        int totalPages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)PerPage));
        page = Math.Clamp(page, 0, totalPages - 1);

        var sb = new StringBuilder();
        // Как AdminPlugin root: title + ровные строки !N label
        sb.Append("<font color='#cccc33' class='fontSize-l'>")
            .Append(WebUtility.HtmlEncode(title));
        if (totalPages > 1)
        {
            sb.Append(" <font color='#aaaaaa' class='fontSize-sm'>")
                .Append(page + 1).Append('/').Append(totalPages)
                .Append("</font>");
        }

        sb.Append("</font><br/>");

        int start = page * PerPage;
        for (int i = 0; i < PerPage && start + i < all.Count; i++)
        {
            sb.Append("<font color='#88ff88'>!")
                .Append(i + 1)
                .Append("</font> ")
                .Append(WebUtility.HtmlEncode(all[start + i].Label))
                .Append("<br/>");
        }

        sb.Append(BuildNavFooterHtml(page, totalPages, fromMainMenu));
        return sb.ToString();
    }

    /// <summary>Как AdminPlugin.BuildCenterMenuNavFooterHtml — !7/!8/!9 в одной строке.</summary>
    private static string BuildNavFooterHtml(int page, int totalPages, bool fromMainMenu)
    {
        const string navSep = " <font color='#555555'>|</font> ";
        var segs = new List<string>();

        bool showBack = page > 0 || fromMainMenu;
        if (showBack)
        {
            string backLabel = page > 0 ? "Назад" : "В !menu";
            segs.Add("<font color='#8888ff'>!7</font> " + WebUtility.HtmlEncode(backLabel));
        }

        if (totalPages > 1 && page + 1 < totalPages)
            segs.Add("<font color='#88ccff'>!8</font> Вперёд");

        segs.Add("<font color='#ff8888'>!9</font> Закрыть");
        return string.Join(navSep, segs) + "<br/>";
    }

    private static string BuildWasdHtml(WasdSession session)
    {
        var sb = new StringBuilder();
        sb.Append("<font color='#cccc33' class='fontSize-l'>")
            .Append(WebUtility.HtmlEncode(session.Title))
            .Append("</font><br/>");

        for (int i = 0; i < session.PageOptions.Count; i++)
        {
            string label = WebUtility.HtmlEncode(session.PageOptions[i].Label);
            if (i == session.SelectedIndex)
                sb.Append("<font color='#88ff88'>► ").Append(label).Append("</font><br/>");
            else
                sb.Append("<font color='#aaaaaa'>  ").Append(label).Append("</font><br/>");
        }

        sb.Append("<font color='#888888'>[W/S] листать · [E] выбрать · [R] выход</font>");
        return sb.ToString();
    }

    private void PollWasd()
    {
        if (_wasdBySteam.Count == 0)
            return;

        long now = Environment.TickCount64;
        foreach (var key in _wasdBySteam.Keys.ToList())
        {
            if (!_wasdBySteam.TryGetValue(key, out var session) || session == null)
                continue;

            var player = FindBySteam(key);
            if (player == null || !player.IsValid || player.IsBot)
            {
                ClearWasd(key);
                StopHtmlSustain(key);
                _openBySteam.Remove(key);
                continue;
            }

            if (!_openBySteam.TryGetValue(key, out var open) || open == null)
            {
                ClearWasd(key);
                continue;
            }

            var buttons = player.Buttons;
            var prev = session.PrevButtons;
            session.PrevButtons = buttons;

            if (session.MovementLocked)
                ApplyMovementLock(player);

            // Поддерживаем WASD-HUD тем же html (анти-мигание)
            open.Html = BuildWasdHtml(session);

            if (now - session.LastActionMs < 120)
                continue;

            bool pressed(PlayerButtons btn) => (buttons & btn) != 0 && (prev & btn) == 0;

            if (pressed(PlayerButtons.Forward))
            {
                session.LastActionMs = now;
                if (session.DigitActions.Count == 0)
                    continue;
                session.SelectedIndex =
                    (session.SelectedIndex - 1 + session.DigitActions.Count) % session.DigitActions.Count;
                open.Html = BuildWasdHtml(session);
                continue;
            }

            if (pressed(PlayerButtons.Back))
            {
                session.LastActionMs = now;
                if (session.DigitActions.Count == 0)
                    continue;
                session.SelectedIndex = (session.SelectedIndex + 1) % session.DigitActions.Count;
                open.Html = BuildWasdHtml(session);
                continue;
            }

            if (pressed(PlayerButtons.Use))
            {
                session.LastActionMs = now;
                if (session.DigitActions.Count == 0)
                    continue;
                session.SelectedIndex = Math.Clamp(session.SelectedIndex, 0, session.DigitActions.Count - 1);
                session.DigitActions[session.SelectedIndex].Action(player);
                continue;
            }

            if (pressed(PlayerButtons.Reload))
            {
                session.LastActionMs = now;
                Close(player);
                player.PrintToChat($" {ChatColors.Yellow}[Advert]{ChatColors.Default} Меню закрыто.");
            }
        }
    }

    private void TryResolve()
    {
        if (_api != null)
            return;

        try
        {
            _api = _capability.Get();
            if (_api != null)
            {
                Console.WriteLine("[AdvertPlugin] MenuSelector API подключён (capability)");
                return;
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "MenuSelector", StringComparison.OrdinalIgnoreCase));
            if (assembly == null)
            {
                if (!_resolveLogged)
                {
                    Console.WriteLine("[AdvertPlugin] MenuSelector не загружен — по умолчанию HTML.");
                    _resolveLogged = true;
                }

                return;
            }

            var pluginType = assembly.GetType("MenuSelector.MenuSelectorPlugin");
            var capProp = pluginType?.GetProperty("MenuSelectorCapability", BindingFlags.Public | BindingFlags.Static);
            var cap = capProp?.GetValue(null);
            if (cap == null)
                return;

            var getMethod = cap.GetType().GetMethod("Get", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            var api = getMethod?.Invoke(cap, null);
            if (api == null)
                return;

            _api = api as IMenuSelectorAPI ?? new MenuSelectorApiBridge(api);
            Console.WriteLine("[AdvertPlugin] MenuSelector API подключён (reflection)");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AdvertPlugin] MenuSelector resolve: {ex.Message}");
        }
        finally
        {
            _resolveLogged = true;
        }
    }

    private void ClearWasd(string steam)
    {
        if (_wasdBySteam.TryGetValue(steam, out var session) && session != null)
        {
            var player = FindBySteam(steam);
            if (player != null)
                RestoreMovement(player, session);
        }

        _wasdBySteam.Remove(steam);
    }

    private void StopHtmlSustain(string steam)
    {
        if (!_htmlSustainBySteam.Remove(steam, out var h) || h == null)
            return;

        try { h.Repeat.Kill(); } catch { /* ignore */ }
        try { h.Expire?.Kill(); } catch { /* ignore */ }
    }

    private static void ApplyMovementLock(CCSPlayerController player)
    {
        try
        {
            var pawn = player.PlayerPawn?.Value;
            if (pawn == null || !pawn.IsValid)
                return;
            if (Math.Abs(pawn.VelocityModifier) > 0.0001f)
            {
                pawn.VelocityModifier = 0f;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
            }
        }
        catch { /* ignore */ }
    }

    private static void RestoreMovement(CCSPlayerController player, WasdSession session)
    {
        if (!session.MovementLocked)
            return;
        session.MovementLocked = false;
        try
        {
            var pawn = player.PlayerPawn?.Value;
            if (pawn == null || !pawn.IsValid)
                return;
            float restore = session.SavedVelocityModifier > 0.001f ? session.SavedVelocityModifier : 1f;
            pawn.VelocityModifier = restore;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
        }
        catch { /* ignore */ }
    }

    private static float CaptureVelocity(CCSPlayerController player)
    {
        try
        {
            var pawn = player.PlayerPawn?.Value;
            if (pawn == null || !pawn.IsValid)
                return 1f;
            float mod = pawn.VelocityModifier;
            return mod > 0.001f ? mod : 1f;
        }
        catch
        {
            return 1f;
        }
    }

    private static string GetSteamKey(CCSPlayerController player)
    {
        ulong id = player.AuthorizedSteamID?.SteamId64 ?? player.SteamID;
        return id == 0 ? string.Empty : id.ToString();
    }

    private static CCSPlayerController? FindBySteam(string steam)
    {
        if (!ulong.TryParse(steam, out var sid))
            return null;
        return Utilities.GetPlayers().FirstOrDefault(p =>
            p is { IsValid: true, IsBot: false } &&
            (p.AuthorizedSteamID?.SteamId64 ?? p.SteamID) == sid);
    }

    private sealed class MenuSelectorApiBridge : IMenuSelectorAPI
    {
        private readonly object _inner;
        private readonly MethodInfo? _get;

        public MenuSelectorApiBridge(object inner)
        {
            _inner = inner;
            _get = inner.GetType().GetMethod("GetPlayerMenuType", BindingFlags.Public | BindingFlags.Instance);
        }

        public MenuType GetPlayerMenuType(CCSPlayerController player)
        {
            if (_get == null)
                return MenuType.HtmlMenu;

            var result = _get.Invoke(_inner, [player]);
            if (result == null)
                return MenuType.HtmlMenu;
            if (result is MenuType mt)
                return mt;

            return Enum.IsDefined(typeof(MenuType), Convert.ToInt32(result))
                ? (MenuType)Convert.ToInt32(result)
                : MenuType.HtmlMenu;
        }
    }
}
