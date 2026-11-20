using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace AdvertPlugin;

public class AdvertPlugin : BasePlugin, IPluginConfig<AdvertConfig>, IAdvertMenuApi
{
    public override string ModuleName => "Advert";
    public override string ModuleAuthor => "cody & pRfect";
    public override string ModuleVersion => "1.6.2";

    public AdvertConfig Config { get; set; } = new();

    private const int LowOnlineThreshold = 5;
    private const int MediumOnlineThreshold = 15;

    /// <summary>Первый показ после загрузки (сек). Фиксированный — в Load() игровые API ещё недоступны.</summary>
    private const float StartupDelay = 90.0f;

    /// <summary>Интервал между сообщениями при малом онлайне (1–5 игроков).</summary>
    private const float IntervalLowOnline = 90.0f;

    /// <summary>Интервал при среднем онлайне (6–15 игроков).</summary>
    private const float IntervalMediumOnline = 120.0f;

    /// <summary>Интервал при большом онлайне (16+ игроков).</summary>
    private const float IntervalHighOnline = 150.0f;

    private const float SalePollMinSeconds = 30.0f;
    private const float SalePollMaxSeconds = 600.0f;
    private const float SaleHttpTimeoutMinSeconds = 8.0f;
    private const float SaleHttpTimeoutMaxSeconds = 60.0f;

    /// <summary>Если любая реклама была недавно — пуш скидки откладываем.</summary>
    private const float DiscountFlashRecentAdvertSeconds = 10.0f;

    /// <summary>Задержка пуша скидки, когда предыдущая реклама была &lt; 10 с назад.</summary>
    private const float DiscountFlashDelaySeconds = 15.0f;

    private CounterStrikeSharp.API.Modules.Timers.Timer? _startupTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _rotationTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _salePollTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _discountFlashTimer;
    private Action[] _rotation = [];
    private int _messageIndex;
    private DateTimeOffset _lastAdvertUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSaleErrorLogUtc = DateTimeOffset.MinValue;
    private float _saleHttpTimeoutApplied;

    private AdvertMenuUi _menuUi = null!;
    private AdminMenuBridge _adminMenu = null!;

    private HttpClient? _saleHttp;
    private readonly object _saleLock = new();
    private CachedShopSale? _activeSale;
    private int _saleFetchInFlight;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true
    };

    private static readonly Dictionary<string, string> SaleCategoryLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["all"] = "на всё в магазине",
        ["vip"] = "на привилегии",
        ["admin"] = "на админки",
        ["masks"] = "на маски",
        ["bags"] = "на рюкзаки",
        ["models"] = "на модели",
        ["knives"] = "на ножи",
        ["weapons"] = "на оружия",
        ["dances"] = "на танцы"
    };

    public void OnConfigParsed(AdvertConfig config)
    {
        Config = config;
        EnsureSaleHttpClient();
        RebuildRotation();
        RestartSalePolling();
        Console.WriteLine($"[AdvertPlugin] Конфиг загружен. Активных сообщений в ротации: {_rotation.Length}");
    }

    public override void Load(bool hotReload)
    {
        _menuUi = new AdvertMenuUi(this);
        _adminMenu = new AdminMenuBridge(this);
        _menuUi.Init();

        AddCommand("css_advert", "Меню управления рекламой (разработчики) / соцсети", OnAdvertCommand);
        AddCommand("css_rekl", "Показать благодарность игрокам", OnThankCommand);
        AddCommand("css_moders", "Объявить о наборе модераторов", OnModersCommand);
        AddCommand("css_kill", "Убить себя", OnKillCommand);
        AddCommand("css_advert_reload", "Перезагрузить конфиг рекламы", OnReloadConfigCommand);

        // Меню: !1–!9 — say Pre (надёжнее OnPlayerChat) + listener как запасной путь
        AddCommandListener("say", OnSayAdvertMenuDigit, HookMode.Pre);
        AddCommandListener("say_team", OnSayAdvertMenuDigit, HookMode.Pre);
        RegisterListener<Listeners.OnPlayerChat>(OnPlayerChatMenuDigit);

        RebuildRotation();
        _messageIndex = 0;
        EnsureSaleHttpClient();
        RestartSalePolling();

        _startupTimer = AddTimer(StartupDelay, () =>
        {
            ShowNextMessage();
            ScheduleNextMessage();
        });

        Console.WriteLine("[AdvertPlugin] Ротация сообщений запущена. Тип меню — из MenuSelector (!menu).");
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _adminMenu.TryRegister();
        AddTimer(3.0f, () => _adminMenu.TryRegister());
    }

    public override void Unload(bool hotReload)
    {
        _startupTimer?.Kill();
        _rotationTimer?.Kill();
        _salePollTimer?.Kill();
        CancelDiscountFlash();
        _startupTimer = null;
        _rotationTimer = null;
        _salePollTimer = null;
        _saleHttp?.Dispose();
        _saleHttp = null;
        _menuUi.Shutdown();
    }

    public void OpenAdvertMenu(CCSPlayerController player)
        => OpenAdvertDevMenuPublic(player, fromMainMenu: true);

    /// <summary>Открыть меню (для AdminPlugin / capability advert:menu).</summary>
    public void OpenAdvertDevMenuPublic(CCSPlayerController player, bool fromMainMenu = false)
    {
        if (!DeveloperAccess.IsDeveloper(player, out var reason))
        {
            Console.WriteLine($"[AdvertPlugin] Открыть меню отказано: {reason}");
            return;
        }

        OpenAdvertDevMenu(player, fromMainMenu);
    }

    private HookResult OnSayAdvertMenuDigit(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not { IsValid: true } || player.IsBot)
            return HookResult.Continue;

        string? text = GetSayArgumentText(info);
        if (string.IsNullOrWhiteSpace(text))
            return HookResult.Continue;

        return _menuUi.TryHandleChatDigit(player, text.Trim())
            ? HookResult.Stop
            : HookResult.Continue;
    }

    private void OnPlayerChatMenuDigit(CCSPlayerController? player, string message, bool _)
    {
        if (player is not { IsValid: true } || string.IsNullOrWhiteSpace(message))
            return;

        _menuUi.TryHandleChatDigit(player, message);
    }

    private static string? GetSayArgumentText(CommandInfo info)
    {
        try
        {
            string argString = (info.ArgString ?? string.Empty).Trim().Trim('"').Trim();
            if (!string.IsNullOrWhiteSpace(argString))
                return argString;
        }
        catch
        {
            // ignore
        }

        if (info.ArgCount < 2)
            return null;

        string s = info.GetArg(1);
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
            s = s.Substring(1, s.Length - 2);

        return s;
    }

    private string GetConfigFilePath()
    {
        var primary = Path.Combine(
            Server.GameDirectory,
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "Advert",
            "Advert.json");

        if (File.Exists(primary))
            return primary;

        var fallback = Path.Combine(
            Server.GameDirectory,
            "csgo",
            "addons",
            "counterstrikesharp",
            "configs",
            "plugins",
            "Advert",
            "Advert.json");

        return File.Exists(fallback) ? fallback : primary;
    }

    private void RebuildRotation()
    {
        var list = new List<Action>();

        if (Config.Commands)
            list.Add(ShowCommandsChatMessage);

        if (Config.ThankYou)
            list.Add(ShowThankYouMessage);

        if (Config.Socials)
            list.Add(ShowAdvertMessage);

        if (Config.RankCommands)
            list.Add(ShowRankCommandsChatMessage);

        if (Config.VipSkins)
            list.Add(ShowVipSkinsMessage);

        if (Config.ThankYou)
            list.Add(ShowThankYouMessage);

        if (Config.VipRounds)
            list.Add(ShowVipRoundMessage);

        if (Config.Moders)
            list.Add(ShowModerMessage);

        if (Config.Discounts && HasActiveSale())
            list.Add(ShowDiscountMessage);

        _rotation = list.ToArray();
        if (_rotation.Length > 0)
            _messageIndex %= _rotation.Length;
        else
            _messageIndex = 0;
    }

    private void SaveConfigToDisk()
    {
        var path = GetConfigFilePath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(Config, JsonOptions);
        File.WriteAllText(path, json);
    }

    private bool TryReloadConfigFromDisk(out string error)
    {
        error = string.Empty;
        var path = GetConfigFilePath();
        if (!File.Exists(path))
        {
            error = $"Конфиг не найден: {path}";
            return false;
        }

        try
        {
            var json = File.ReadAllText(path).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            var config = JsonSerializer.Deserialize<AdvertConfig>(json, JsonOptions);
            if (config == null)
            {
                error = "Не удалось разобрать конфиг.";
                return false;
            }

            OnConfigParsed(config);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int GetOnlinePlayers()
    {
        try
        {
            return Utilities.GetPlayers().Count(p => p is { IsValid: true, IsBot: false });
        }
        catch (NativeException)
        {
            return 0;
        }
    }

    private static float GetMessageInterval()
    {
        var online = GetOnlinePlayers();
        if (online <= LowOnlineThreshold)
            return IntervalLowOnline;
        if (online <= MediumOnlineThreshold)
            return IntervalMediumOnline;
        return IntervalHighOnline;
    }

    private void ScheduleNextMessage()
    {
        _rotationTimer?.Kill();
        _rotationTimer = AddTimer(GetMessageInterval(), () =>
        {
            ShowNextMessage();
            ScheduleNextMessage();
        });
    }

    private void ShowNextMessage()
    {
        if (_rotation.Length == 0 || GetOnlinePlayers() == 0)
            return;

        _rotation[_messageIndex]();
        _messageIndex = (_messageIndex + 1) % _rotation.Length;
        NoteAdvertShown();
    }

    private void NoteAdvertShown()
    {
        _lastAdvertUtc = DateTimeOffset.UtcNow;
    }

    private void CancelDiscountFlash()
    {
        _discountFlashTimer?.Kill();
        _discountFlashTimer = null;
    }

    /// <summary>
    /// Как только скидка появилась в магазине — сразу реклама скидок.
    /// Если другая реклама была &lt; 10 с назад — ждём 15 с и отправляем.
    /// </summary>
    private void ScheduleDiscountFlash()
    {
        CancelDiscountFlash();

        if (!Config.Discounts || !HasActiveSale())
            return;

        var sinceLast = DateTimeOffset.UtcNow - _lastAdvertUtc;
        var delay = sinceLast.TotalSeconds < DiscountFlashRecentAdvertSeconds
            ? DiscountFlashDelaySeconds
            : 0f;

        if (delay <= 0f)
        {
            FireDiscountFlash();
            return;
        }

        _discountFlashTimer = AddTimer(delay, FireDiscountFlash);
    }

    private void FireDiscountFlash()
    {
        _discountFlashTimer = null;

        if (!Config.Discounts || !HasActiveSale())
            return;

        if (GetOnlinePlayers() == 0)
        {
            // Скидка уже есть, игроков ещё нет — повторим чуть позже.
            _discountFlashTimer = AddTimer(DiscountFlashDelaySeconds, FireDiscountFlash);
            return;
        }

        ShowDiscountMessage();
        if (!HasActiveSale())
            return;

        NoteAdvertShown();
        // Сдвигаем обычную ротацию, чтобы сразу после пуша не прилетело ещё одно сообщение.
        ScheduleNextMessage();
    }

    private void OpenAdvertDevMenu(CCSPlayerController player, bool fromMainMenu = false)
    {
        var items = new List<(string Label, Action<CCSPlayerController> OnSelect)>
        {
            ToggleItem("Полезные команды", () => Config.Commands, v => Config.Commands = v, fromMainMenu),
            ToggleItem("Команды рангов", () => Config.RankCommands, v => Config.RankCommands = v, fromMainMenu),
            ToggleItem("Соцсети", () => Config.Socials, v => Config.Socials = v, fromMainMenu),
            ToggleItem("Благодарность", () => Config.ThankYou, v => Config.ThankYou = v, fromMainMenu),
            ToggleItem("VIP — скины", () => Config.VipSkins, v => Config.VipSkins = v, fromMainMenu),
            ToggleItem("VIP — раунды", () => Config.VipRounds, v => Config.VipRounds = v, fromMainMenu),
            ToggleItem("Набор модераторов", () => Config.Moders, v => Config.Moders = v, fromMainMenu),
            ToggleItem("Скидки сайта", () => Config.Discounts, v =>
            {
                Config.Discounts = v;
                RestartSalePolling();
            }, fromMainMenu),
            (
                "Перезагрузить из файла",
                p =>
                {
                    if (!DeveloperAccess.IsDeveloper(p))
                        return;

                    if (TryReloadConfigFromDisk(out var error))
                        p.PrintToChat($" {ChatColors.Green}[Advert]{ChatColors.Default} Конфиг перезагружен. Активных: {_rotation.Length}");
                    else
                        p.PrintToChat($" {ChatColors.Red}[Advert]{ChatColors.Default} Ошибка: {error}");

                    OpenAdvertDevMenu(p, fromMainMenu);
                }
            )
        };

        _menuUi.Open(player, $"Advert · активных: {_rotation.Length}", items, fromMainMenu);
    }

    private (string Label, Action<CCSPlayerController> OnSelect) ToggleItem(
        string title,
        Func<bool> getter,
        Action<bool> setter,
        bool fromMainMenu)
    {
        var enabled = getter();
        var mark = enabled ? "ON" : "OFF";
        return (
            $"[{mark}] {title}",
            player =>
            {
                if (!DeveloperAccess.IsDeveloper(player))
                {
                    return;
                }

                var next = !getter();
                setter(next);
                RebuildRotation();
                SaveConfigToDisk();

                var state = next ? "включено" : "выключено";
                player.PrintToChat($" {ChatColors.Green}[Advert]{ChatColors.Default} {title}: {state}");
                OpenAdvertDevMenu(player, fromMainMenu);
            });
    }

    private static void PrintBanner(string title)
    {
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Orange}⚡ {ChatColors.Gold}Perfect Team {ChatColors.Orange}⚡ {ChatColors.Grey}│ {ChatColors.LightBlue}{title}{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
    }

    private static void PrintFooter()
    {
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
    }

    private void ShowCommandsChatMessage()
    {
        PrintBanner("Полезные команды");
        Server.PrintToChatAll($" {ChatColors.Green}!ws {ChatColors.Grey}— выбор скинов оружия{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!vip {ChatColors.Grey}— меню привилегий{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!kill !suicide {ChatColors.Grey}— самоубийство{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!rs {ChatColors.Grey}— сброс личного счёта {ChatColors.Default}");
        PrintFooter();
    }

    private void ShowRankCommandsChatMessage()
    {
        PrintBanner("Команды рангов");
        Server.PrintToChatAll($" {ChatColors.Green}!rank {ChatColors.Grey}— статистика в чате{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!lvl {ChatColors.Grey}— меню рангов{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!session {ChatColors.Grey}— меню сессии{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!top {ChatColors.Grey}— топ по опыту{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Green}!toptime {ChatColors.Grey}— топ по времени{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowAdvertMessage()
    {
        PrintBanner("Наши соцсети");
        Server.PrintToChatAll($" {ChatColors.Purple}Discord {ChatColors.Grey}→ {ChatColors.Green}discord.gg/urzEBMnPpy{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.LightBlue}Telegram {ChatColors.Grey}→ {ChatColors.Green}t.me/PerfectTeamCS2{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Сайт {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowThankYouMessage()
    {
        PrintBanner("Спасибо за выбор проекта!");
        Server.PrintToChatAll($" {ChatColors.Default}Спасибо что выбрали проект {ChatColors.Gold}Perfect Team{ChatColors.Default}!");
        Server.PrintToChatAll($" {ChatColors.Grey}Приятной игры и хорошего настроения!{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowModerMessage()
    {
        PrintBanner("Набор модераторов");
        Server.PrintToChatAll($" {ChatColors.Default}Ищем {ChatColors.Gold}активных{ChatColors.Default} игроков, знающих правила");
        Server.PrintToChatAll($" {ChatColors.Default}и готовых помогать следить за порядком на серверах.");
        Server.PrintToChatAll($" {ChatColors.Yellow}Заявка {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru/my-request{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowVipRoundMessage()
    {
        PrintBanner("VIP — Кастомные раунды");
        Server.PrintToChatAll($" {ChatColors.Default}Привилегия {ChatColors.Green}Plus {ChatColors.Default}открывает доступ к кастомным раундам.");
        Server.PrintToChatAll($" {ChatColors.Yellow}Команда {ChatColors.Grey}→ {ChatColors.Green}!round{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Подробнее {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowVipSkinsMessage()
    {
        PrintBanner("VIP — Скины оружия");
        Server.PrintToChatAll($" {ChatColors.Default}Скины без ограничений доступны с привилегии {ChatColors.Blue}Standart{ChatColors.Default}.");
        Server.PrintToChatAll($" {ChatColors.Default}Статус от {ChatColors.Red}35 ₽{ChatColors.Default} — команда {ChatColors.Green}!ws{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Магазин {ChatColors.Grey}→ {ChatColors.Green}perfecteam.ru/shop{ChatColors.Default}");
        PrintFooter();
    }

    private void ShowDiscountMessage()
    {
        var sale = GetActiveSaleSnapshot();
        if (sale == null)
        {
            SetActiveSale(null);
            return;
        }

        var remaining = sale.EndsAtUtc - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            SetActiveSale(null);
            return;
        }

        var brand = string.IsNullOrWhiteSpace(Config.SaleBrand) ? "Perfect Team" : Config.SaleBrand.Trim();
        var shopUrl = string.IsNullOrWhiteSpace(Config.SaleShopUrl) ? "https://perfecteam.ru/shop" : Config.SaleShopUrl.Trim();
        var remainingLabel = FormatSaleRemaining(remaining);

        Server.PrintToChatAll($" {ChatColors.Orange}⚡ {ChatColors.Gold}Perfect Team {ChatColors.Orange}⚡ {ChatColors.LightBlue}Скидки в магазине{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Gold}━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Default}На {ChatColors.LightYellow}{brand}{ChatColors.Default} сейчас {ChatColors.LightRed}−{sale.Percent}%{ChatColors.Default} {sale.Label}");
        Server.PrintToChatAll($" {ChatColors.Grey}Осталось:{ChatColors.Default} {ChatColors.Orange}{remainingLabel}{ChatColors.Default}");
        Server.PrintToChatAll($" {ChatColors.Yellow}Купить {ChatColors.Grey}→ {ChatColors.Green}{shopUrl}{ChatColors.Default}");
        PrintFooter();
    }

    private bool HasActiveSale()
    {
        lock (_saleLock)
        {
            return _activeSale != null && _activeSale.EndsAtUtc > DateTimeOffset.UtcNow;
        }
    }

    private CachedShopSale? GetActiveSaleSnapshot()
    {
        lock (_saleLock)
        {
            if (_activeSale == null || _activeSale.EndsAtUtc <= DateTimeOffset.UtcNow)
                return null;
            return _activeSale;
        }
    }

    private void EnsureSaleHttpClient()
    {
        var timeoutSec = Math.Clamp(
            Config.SaleHttpTimeoutSeconds <= 0 ? 25f : Config.SaleHttpTimeoutSeconds,
            SaleHttpTimeoutMinSeconds,
            SaleHttpTimeoutMaxSeconds);

        if (_saleHttp != null && Math.Abs(_saleHttpTimeoutApplied - timeoutSec) < 0.01f)
            return;

        _saleHttp?.Dispose();
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(Math.Min(10, timeoutSec)),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = System.Net.DecompressionMethods.All
        };

        _saleHttp = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(timeoutSec)
        };
        _saleHttp.DefaultRequestHeaders.UserAgent.ParseAdd($"AdvertPlugin/{ModuleVersion}");
        _saleHttp.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        _saleHttpTimeoutApplied = timeoutSec;
    }

    private void RestartSalePolling()
    {
        _salePollTimer?.Kill();
        _salePollTimer = null;

        if (!Config.Discounts)
        {
            CancelDiscountFlash();
            SetActiveSale(null);
            return;
        }

        EnsureSaleHttpClient();
        RequestSaleRefresh();

        var interval = Math.Clamp(Config.SalePollSeconds, SalePollMinSeconds, SalePollMaxSeconds);
        _salePollTimer = AddTimer(interval, () =>
        {
            if (!Config.Discounts)
                return;
            RequestSaleRefresh();
        }, TimerFlags.REPEAT);
    }

    private void RequestSaleRefresh()
    {
        if (Interlocked.CompareExchange(ref _saleFetchInFlight, 1, 0) != 0)
            return;

        var url = string.IsNullOrWhiteSpace(Config.SaleApiUrl)
            ? "https://perfecteam.ru/api/shop/sale"
            : Config.SaleApiUrl.Trim();

        _ = Task.Run(async () =>
        {
            try
            {
                EnsureSaleHttpClient();
                var http = _saleHttp;
                if (http == null)
                    return;

                using var response = await http.GetAsync(url).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var parsed = ParseBestSale(json);

                Server.NextFrame(() => SetActiveSale(parsed));
            }
            catch (TaskCanceledException ex)
            {
                // Timeout HttpClient приходит как TaskCanceledException — не спамим каждую минуту.
                LogSaleErrorThrottled($"таймаут запроса ({_saleHttpTimeoutApplied:0} с): {url}", ex);
            }
            catch (HttpRequestException ex)
            {
                LogSaleErrorThrottled($"сеть: {ex.Message}", ex);
            }
            catch (Exception ex)
            {
                LogSaleErrorThrottled(ex.Message, ex);
            }
            finally
            {
                Interlocked.Exchange(ref _saleFetchInFlight, 0);
            }
        });
    }

    private void LogSaleErrorThrottled(string message, Exception? ex = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastSaleErrorLogUtc < TimeSpan.FromMinutes(2))
            return;

        _lastSaleErrorLogUtc = now;
        Console.WriteLine($"[AdvertPlugin] Ошибка опроса скидок: {message}");
        if (ex?.InnerException != null)
            Console.WriteLine($"[AdvertPlugin]   → {ex.InnerException.Message}");
    }

    private void SetActiveSale(CachedShopSale? sale)
    {
        var hadSale = HasActiveSale();
        lock (_saleLock)
        {
            _activeSale = sale;
        }

        var hasSale = sale != null && sale.EndsAtUtc > DateTimeOffset.UtcNow;
        if (hadSale != hasSale)
            RebuildRotation();

        if (!hadSale && hasSale)
            ScheduleDiscountFlash();
        else if (!hasSale)
            CancelDiscountFlash();
    }

    private static CachedShopSale? ParseBestSale(string json)
    {
        var payload = JsonSerializer.Deserialize<ShopSaleApiResponse>(json, JsonOptions);
        if (payload?.Sales == null || payload.Sales.Count == 0)
        {
            // Совместимость: только поле sale (глобальная)
            if (payload?.Sale != null && TryMakeCachedSale(payload.Sale, "all", out var single))
                return single;
            return null;
        }

        var active = new List<(string Category, ShopSaleDto Dto, DateTimeOffset EndsAt)>();
        foreach (var (category, dto) in payload.Sales)
        {
            if (!IsSaleDtoActive(dto, out var endsAt))
                continue;
            active.Add((category, dto, endsAt));
        }

        if (active.Count == 0)
            return null;

        // «all» перекрывает категории
        var allIdx = active.FindIndex(x => x.Category.Equals("all", StringComparison.OrdinalIgnoreCase));
        if (allIdx >= 0)
        {
            var all = active[allIdx];
            return BuildCachedSale(all.Category, all.Dto.Percent, all.EndsAt, active.Select(a => a.Category));
        }

        // Приоритет: vip/admin, затем максимальный %
        var preferred = active
            .OrderByDescending(x => CategoryPriority(x.Category))
            .ThenByDescending(x => x.Dto.Percent)
            .ThenBy(x => x.EndsAt)
            .First();

        return BuildCachedSale(preferred.Category, preferred.Dto.Percent, preferred.EndsAt, active.Select(a => a.Category));
    }

    private static bool TryMakeCachedSale(ShopSaleDto dto, string category, out CachedShopSale? sale)
    {
        sale = null;
        if (!IsSaleDtoActive(dto, out var endsAt))
            return false;
        sale = BuildCachedSale(category, dto.Percent, endsAt, new[] { category });
        return true;
    }

    private static bool IsSaleDtoActive(ShopSaleDto? dto, out DateTimeOffset endsAt)
    {
        endsAt = default;
        if (dto == null || dto.Percent <= 0)
            return false;

        if (!string.IsNullOrWhiteSpace(dto.EndsAt) &&
            DateTimeOffset.TryParse(dto.EndsAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out endsAt) &&
            endsAt > DateTimeOffset.UtcNow)
        {
            return true;
        }

        // Fallback: remainingMs с сервера
        if (dto.RemainingMs > 0)
        {
            endsAt = DateTimeOffset.UtcNow.AddMilliseconds(dto.RemainingMs);
            return true;
        }

        return false;
    }

    private static CachedShopSale BuildCachedSale(
        string primaryCategory,
        int percent,
        DateTimeOffset endsAt,
        IEnumerable<string> activeCategories)
    {
        var cats = activeCategories
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct()
            .ToList();

        return new CachedShopSale
        {
            Percent = Math.Clamp(percent, 1, 90),
            EndsAtUtc = endsAt,
            Label = BuildSaleLabel(primaryCategory, cats)
        };
    }

    private static string BuildSaleLabel(string primaryCategory, List<string> activeCategories)
    {
        if (activeCategories.Any(c => c == "all") || primaryCategory.Equals("all", StringComparison.OrdinalIgnoreCase))
            return SaleCategoryLabels["all"];

        var hasVip = activeCategories.Contains("vip");
        var hasAdmin = activeCategories.Contains("admin");
        if (hasVip && hasAdmin)
            return "на привилегии и админки";
        if (hasVip)
            return SaleCategoryLabels["vip"];
        if (hasAdmin)
            return SaleCategoryLabels["admin"];

        if (SaleCategoryLabels.TryGetValue(primaryCategory, out var label))
            return label;

        return "в магазине";
    }

    private static int CategoryPriority(string category) => category.ToLowerInvariant() switch
    {
        "vip" => 3,
        "admin" => 3,
        "masks" => 2,
        "bags" => 2,
        _ => 1
    };

    private static string FormatSaleRemaining(TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;

        var days = (int)remaining.TotalDays;
        var hours = remaining.Hours;
        var mins = remaining.Minutes;

        if (days > 0)
            return $"{days} дн. {hours} ч. {mins} мин";
        if (hours > 0)
            return $"{hours} ч. {mins} мин";
        if (mins > 0)
            return $"{mins} мин";
        return $"{Math.Max(1, (int)remaining.TotalSeconds)} сек";
    }

    private void OnKillCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true } || !player.PawnIsAlive)
            return;

        player.CommitSuicide(explode: false, force: true);
    }

    private void OnAdvertCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player is not { IsValid: true })
        {
            ShowAdvertMessage();
            return;
        }

        if (DeveloperAccess.IsDeveloper(player, out var reason))
        {
            OpenAdvertDevMenu(player, fromMainMenu: false);
            return;
        }

        // Диагностика только в консоль сервера — игрокам без доступа просто показываем соцсети.
        Console.WriteLine($"[AdvertPlugin] !advert без меню: {reason}");
        ShowAdvertMessage();
    }

    private void OnThankCommand(CCSPlayerController? player, CommandInfo command)
    {
        ShowThankYouMessage();
    }

    private void OnModersCommand(CCSPlayerController? player, CommandInfo command)
    {
        ShowModerMessage();
    }

    private void OnReloadConfigCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null)
        {
            if (!DeveloperAccess.IsDeveloper(player))
                return;

            if (TryReloadConfigFromDisk(out var playerError))
                command.ReplyToCommand($"[Advert] Конфиг перезагружен. Активных сообщений: {_rotation.Length}");
            else
                command.ReplyToCommand($"[Advert] Ошибка: {playerError}");
            return;
        }

        if (TryReloadConfigFromDisk(out var error))
            Console.WriteLine($"[AdvertPlugin] Конфиг перезагружен. Активных сообщений: {_rotation.Length}");
        else
            Console.WriteLine($"[AdvertPlugin] {error}");
    }

    private sealed class CachedShopSale
    {
        public int Percent { get; init; }
        public DateTimeOffset EndsAtUtc { get; init; }
        public string Label { get; init; } = "в магазине";
    }

    private sealed class ShopSaleApiResponse
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; set; }

        [JsonPropertyName("sales")]
        public Dictionary<string, ShopSaleDto>? Sales { get; set; }

        [JsonPropertyName("sale")]
        public ShopSaleDto? Sale { get; set; }
    }

    private sealed class ShopSaleDto
    {
        [JsonPropertyName("active")]
        public bool Active { get; set; }

        [JsonPropertyName("percent")]
        public int Percent { get; set; }

        [JsonPropertyName("endsAt")]
        public string? EndsAt { get; set; }

        [JsonPropertyName("remainingMs")]
        public long RemainingMs { get; set; }

        [JsonPropertyName("category")]
        public string? Category { get; set; }
    }
}
